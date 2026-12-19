using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DshSelectionHelper.Native;
using DshSelectionHelper.Services;
using DshSelectionHelper.UI;

namespace DshSelectionHelper.Core;

/// <summary>
/// Owns the single helper lifecycle: mouse gesture -> preflight -> translate
/// button -> capture -> request/response UI. All mutable state is UI-thread
/// affine; worker-thread events are posted to the dispatcher and never mutate
/// it directly.
/// </summary>
internal sealed class AppController : IDisposable
{
    private const int DefaultMaxChars = 6000;
    private const int MinimumMaxChars = 1;
    private const int MaximumMaxChars = 200000;
    private const double FloatGapDip = 14.0;
    private const double ButtonGapDip = 10.0;
    private const double ShadowMarginDip = 8.0;

    private readonly Dispatcher _dispatcher;
    private readonly HelperEnvironment _environment;
    private readonly MouseHook _mouseHook = new();
    private readonly SelectionCaptureService _captures = new();
    private readonly PipeClient _pipe = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _focusLossTimer;
    private readonly DispatcherTimer _toastTimer;

    // Master switch. The Host's initial settings message is authoritative; the
    // permissive default only avoids a dead helper if that message is delayed.
    private bool _enabled = true;
    private int _maxChars = DefaultMaxChars;
    private volatile bool _exiting;
    private int _disposed;
    private int _shutdownRequested;

    // Hook / gesture / preflight state.
    private long _latestHookSerial;
    private int _epoch;
    private CancellationTokenSource? _preflightCts;
    private CancellationTokenSource? _captureCts;
    private TargetWindowInfo? _pendingTarget;
    private PointAnchor _buttonAnchor = new(0, 0);
    private TranslateButtonWindow? _buttonWindow;
    private readonly CoalescedUiAction _buttonPosition;
    private bool _buttonPositioning;

    // Local error toast state.
    private ErrorToastWindow? _toastWindow;
    private PointAnchor _toastAnchor = new(0, 0);
    private readonly CoalescedUiAction _toastPosition;
    private bool _toastPositioning;

    // Float / request state.
    private string? _currentId;
    private string _currentSource = string.Empty;
    private bool _pending;
    private TranslationWindow? _floatWindow;
    private PointAnchor _floatAnchor = new(0, 0);
    private bool _floatUserMoved;
    private int _floatUserLeft;
    private int _floatUserTop;
    private readonly CoalescedUiAction _floatPosition;
    private bool _floatPositioning;

    // Outgoing NDJSON writes are chained to preserve cancel/retry/translate order.
    private Task _sendChain = Task.CompletedTask;

    public AppController(Dispatcher dispatcher, HelperEnvironment environment)
    {
        _dispatcher = dispatcher;
        _environment = environment;
        _focusLossTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(140)
        };
        _focusLossTimer.Tick += OnFocusLossTick;
        _toastTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(3800)
        };
        _toastTimer.Tick += OnToastTimerTick;
        _buttonPosition = new CoalescedUiAction(dispatcher);
        _toastPosition = new CoalescedUiAction(dispatcher);
        _floatPosition = new CoalescedUiAction(dispatcher);
    }

    public async Task StartAsync()
    {
        _mouseHook.GestureDetected += OnGestureFromHook;
        _mouseHook.PointerInterrupted += OnPointerInterruptedFromHook;
        _pipe.LineReceived += OnPipeLineFromWorker;
        _pipe.Disconnected += OnPipeDisconnectedFromWorker;

        _mouseHook.Start();
        Diagnostics.Log("startup: mouse hook installed");
        await _pipe.ConnectAndSendHelloAsync(
            _environment.Token,
            TimeSpan.FromSeconds(5),
            _lifetime.Token);
        Diagnostics.Log("startup: hello sent");
    }

    // ---------------------------------------------------------------------
    // Pipe: background events are marshalled to the dispatcher.
    // ---------------------------------------------------------------------

    private void OnPipeLineFromWorker(string line)
    {
        PostToUi(() => HandlePipeLine(line));
    }

    private void OnPipeDisconnectedFromWorker()
    {
        RequestExit("pipe-disconnected");
    }

    private void PostToUi(Action action)
    {
        try
        {
            if (_exiting || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            {
                return;
            }

            _dispatcher.BeginInvoke(DispatcherPriority.Send, action);
        }
        catch (Exception exception)
        {
            if (!_exiting)
            {
                Diagnostics.LogException("dispatcher post", exception);
            }
        }
    }

    private void QueueSend(object message)
    {
        var previous = _sendChain;
        _sendChain = SendAfterAsync(previous, message);
    }

    private async Task SendAfterAsync(Task previous, object message)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // The preceding write reported its own failure.
        }

        if (_exiting)
        {
            return;
        }

        try
        {
            await _pipe.SendAsync(message, _lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_exiting || _lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!_exiting)
            {
                Diagnostics.LogException("pipe send", exception);
                RequestExit("pipe-send-failed");
            }
        }
    }

    private void HandlePipeLine(string line)
    {
        if (_exiting)
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            switch (typeElement.GetString())
            {
                case "settings":
                    ApplySettings(root);
                    break;
                case "phase":
                    if (TryGetString(root, "phase", out var phaseName)) Diagnostics.Log($"host phase={phaseName}");
                    HandlePhase(root);
                    break;
                case "delta":
                    HandleDelta(root);
                    break;
                case "done":
                    Diagnostics.Log("host result=done");
                    HandleDone(root);
                    break;
                case "error":
                    Diagnostics.Log("host result=error");
                    HandleError(root);
                    break;
                default:
                    break;
            }
        }
        catch (JsonException)
        {
            // A malformed line is ignored; a dead pipe is handled by the read loop.
        }
        catch (Exception exception)
        {
            if (!_exiting)
            {
                Diagnostics.LogException("pipe message", exception);
            }
        }
    }

    private void ApplySettings(JsonElement root)
    {
        bool? enabled = null;
        int? maxChars = null;

        if (root.TryGetProperty("enabled", out var enabledElement)
            && (enabledElement.ValueKind == JsonValueKind.True || enabledElement.ValueKind == JsonValueKind.False))
        {
            enabled = enabledElement.GetBoolean();
        }

        if (root.TryGetProperty("maxChars", out var maxCharsElement)
            && maxCharsElement.ValueKind == JsonValueKind.Number)
        {
            if (maxCharsElement.TryGetInt32(out var integerValue))
            {
                maxChars = Math.Clamp(integerValue, MinimumMaxChars, MaximumMaxChars);
            }
            else if (maxCharsElement.TryGetDouble(out var doubleValue) && double.IsFinite(doubleValue))
            {
                maxChars = Math.Clamp((int)Math.Floor(doubleValue), MinimumMaxChars, MaximumMaxChars);
            }
        }

        if (maxChars.HasValue)
        {
            _maxChars = maxChars.Value;
        }

        if (enabled.HasValue)
        {
            if (_enabled != enabled.Value)
            {
                Diagnostics.Log($"settings: enabled={enabled.Value.ToString().ToLowerInvariant()} maxChars={_maxChars}");
            }

            _enabled = enabled.Value;
            if (!_enabled)
            {
                DisableUi();
            }
        }
    }

    private bool IsCurrentPending(JsonElement root, out string id, out string? text)
    {
        id = string.Empty;
        text = null;
        if (!_pending || _currentId is null || _floatWindow is null)
        {
            return false;
        }

        if (!TryGetString(root, "id", out id) || !string.Equals(id, _currentId, StringComparison.Ordinal))
        {
            return false;
        }

        if (root.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String)
        {
            text = textElement.GetString();
        }

        return true;
    }

    private void HandlePhase(JsonElement root)
    {
        if (!IsCurrentPending(root, out _, out _) || !TryGetString(root, "phase", out var phase))
        {
            return;
        }

        if (phase == "preparing")
        {
            _floatWindow!.SetPhase(TranslationUiPhase.Preparing);
        }
        else if (phase == "translating")
        {
            _floatWindow!.SetPhase(TranslationUiPhase.Translating);
        }
    }

    private void HandleDelta(JsonElement root)
    {
        if (!IsCurrentPending(root, out _, out var text) || text is null)
        {
            return;
        }

        _floatWindow!.AppendDelta(text);
    }

    private void HandleDone(JsonElement root)
    {
        if (!IsCurrentPending(root, out _, out var text) || text is null)
        {
            return;
        }

        _pending = false;
        _floatWindow!.ShowDone(text);
    }

    private void HandleError(JsonElement root)
    {
        if (!IsCurrentPending(root, out _, out _))
        {
            return;
        }

        var message = TryGetString(root, "message", out var provided) ? provided : string.Empty;
        var retryable = root.TryGetProperty("retryable", out var retryableElement)
            && retryableElement.ValueKind == JsonValueKind.True;
        _pending = false;
        _floatWindow!.ShowError(message, retryable);
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var candidate = element.GetString();
        if (candidate is null)
        {
            return false;
        }

        value = candidate;
        return true;
    }

    private void DisableUi()
    {
        InvalidateInteractions();
        _pendingTarget = null;
        HideButtonCore();
        HideToast();
        CloseCurrentTranslation(sendCancel: true);
    }

    // ---------------------------------------------------------------------
    // Mouse-hook notifications (always marshalled onto the UI thread).
    // ---------------------------------------------------------------------

    private void OnGestureFromHook(SelectionGesture gesture) => PostToUi(() => HandleGesture(gesture));
    private void OnPointerInterruptedFromHook(long serial) => PostToUi(() => HandlePointerInterrupted(serial));

    private bool AcceptHookSerial(long serial)
    {
        if (serial <= _latestHookSerial)
        {
            return false;
        }

        _latestHookSerial = serial;
        return true;
    }

    private void InvalidateInteractions()
    {
        _epoch++;
        CancelPreflight();
        CancelCapture();
    }

    private void CancelPreflight()
    {
        var cts = _preflightCts;
        _preflightCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
            }
        }
    }

    private void CancelCapture()
    {
        var cts = _captureCts;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
            }
        }
    }

    private void HandleGesture(SelectionGesture gesture)
    {
        Diagnostics.Log($"mouse gesture={gesture.Kind} at=({gesture.ReleasePoint.X},{gesture.ReleasePoint.Y}) serial={gesture.Serial}");
        if (!AcceptHookSerial(gesture.Serial))
        {
            return;
        }

        InvalidateInteractions();
        _pendingTarget = null;
        HideButtonCore();
        if (!_enabled || _exiting)
        {
            return;
        }

        StartPreflight(gesture, _epoch);
    }

    private void HandlePointerInterrupted(long serial)
    {
        if (!AcceptHookSerial(serial))
        {
            return;
        }

        InvalidateInteractions();
        _pendingTarget = null;
        HideButtonCore();
    }

    private void StartPreflight(SelectionGesture gesture, int epoch)
    {
        CancelPreflight();
        var cts = new CancellationTokenSource();
        _preflightCts = cts;
        _ = PreflightAndShowButtonAsync(gesture, epoch, cts);
    }

    private async Task PreflightAndShowButtonAsync(SelectionGesture gesture, int epoch, CancellationTokenSource cts)
    {
        try
        {
            if (!_enabled || _exiting || epoch != _epoch)
            {
                return;
            }

            if (!WindowInspector.TryDescribeTarget(gesture.ReleasePoint, out var target, out var reason)
                || target is null)
            {
                Diagnostics.Log($"preflight skipped: target rejected reason={reason}");
                return;
            }

            if (WindowInspector.IsPasswordFieldAt(gesture.ReleasePoint))
            {
                Diagnostics.Log("preflight skipped: password-box style");
                return;
            }

            var clipboardFirst = WindowInspector.ShouldUseClipboardFirst(target);
            // UIA is also the preflight check: an empty range means this drag
            // selected no text. It retries there briefly because Chromium can
            // publish a just-made selection late. Clipboard-first PDF readers
            // have no usable UIA selection and remain drag candidates.
            if (!clipboardFirst
                && !await _captures.HasTextSelectionAsync(gesture.ReleasePoint, cts.Token))
            {
                Diagnostics.Log($"preflight skipped: no text selection process={target.ProcessName} point={target.PointClass}");
                return;
            }
            if (clipboardFirst) Diagnostics.Log("preflight: clipboard-first PDF gesture");

            if (cts.IsCancellationRequested
                || !_enabled
                || _exiting
                || epoch != _epoch
                || gesture.Serial != _mouseHook.CurrentSerial
                || WindowInspector.IsPasswordFieldAt(gesture.ReleasePoint)
                || !WindowInspector.IsSourceStillForeground(target))
            {
                Diagnostics.Log("preflight skipped: stale or foreground changed");
                return;
            }

            _pendingTarget = target;
            _buttonAnchor = new PointAnchor(gesture.ReleasePoint.X, gesture.ReleasePoint.Y);
            ShowButtonCore();
            Diagnostics.Log($"button shown: process={target.ProcessName} root={target.RootClass} point={target.PointClass}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (!_exiting)
            {
                Diagnostics.LogException("selection preflight", exception);
            }
        }
        finally
        {
            if (ReferenceEquals(_preflightCts, cts))
            {
                _preflightCts = null;
            }

            cts.Dispose();
        }
    }

    private void HandleButtonPressed(long serial)
    {
        Diagnostics.Log("translate button pressed");
        if (!AcceptHookSerial(serial))
        {
            return;
        }

        ActivatePendingButton();
    }

    private void OnButtonClickedFromUi()
    {
        Diagnostics.Log("translate button clicked");
        ActivatePendingButton();
    }

    private void ActivatePendingButton()
    {
        if (!_enabled || _exiting)
        {
            _pendingTarget = null;
            HideButtonCore();
            return;
        }

        var target = _pendingTarget;
        InvalidateInteractions();
        _pendingTarget = null;
        HideButtonCore();
        if (target is null)
        {
            return;
        }

        if (!WindowInspector.IsSourceStillForeground(target))
        {
            Diagnostics.Log("button ignored: source window no longer foreground");
            ShowLocalError("源窗口已失去焦点，请重新选择文字", new PointAnchor(target.Anchor.X, target.Anchor.Y));
            return;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _captureCts = cts;
        _ = CaptureAndTranslateAsync(target, _epoch, cts);
    }

    // ---------------------------------------------------------------------
    // Translate button window (never activated; clicks are hook-consumed).
    // ---------------------------------------------------------------------

    private void ShowButtonCore()
    {
        if (!_enabled || _exiting || _pendingTarget is null)
        {
            return;
        }

        try
        {
            if (_buttonWindow is null)
            {
                _buttonWindow = new TranslateButtonWindow();
                _buttonWindow.SizeChanged += (_, _) => ScheduleButtonPosition();
                _buttonWindow.DpiChanged += (_, _) => ScheduleButtonPosition();
                _buttonWindow.Clicked += OnButtonClickedFromUi;
            }

            _buttonWindow.Opacity = 0;
            if (!_buttonWindow.IsVisible)
            {
                _buttonWindow.Show();
            }

            PositionButtonNow();
            _buttonWindow.Opacity = 1;
            _mouseHook.SetButtonRegion(_buttonWindow.GetHitRegion());
            _focusLossTimer.Start();
        }
        catch (Exception exception)
        {
            Diagnostics.LogException("show translate button", exception);
            InvalidateInteractions();
            _pendingTarget = null;
            HideButtonCore();
        }
    }

    private void ScheduleButtonPosition()
    {
        if (_exiting) return;
        _buttonPosition.Schedule(() =>
        {
            if (_buttonWindow?.IsVisible == true && _pendingTarget is not null) PositionButtonNow();
        });
    }

    private void PositionButtonNow()
    {
        var window = _buttonWindow;
        if (window is null || !window.IsVisible || _pendingTarget is null || _buttonPositioning)
        {
            return;
        }

        _buttonPositioning = true;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            var layout = MonitorLayout.ForPoint(new POINT(_buttonAnchor.X, _buttonAnchor.Y));
            var (x, y) = WindowPlacement.NearAnchor(
                rect,
                new POINT(_buttonAnchor.X, _buttonAnchor.Y),
                layout,
                ButtonGapDip,
                ShadowMarginDip,
                edgeDip: 4.0);
            if (rect.Left != x || rect.Top != y)
            {
                WindowPlacement.MoveWithoutActivation(hwnd, x, y);
            }

            _mouseHook.SetButtonRegion(window.IsVisible ? window.GetHitRegion() : null);
        }
        finally
        {
            _buttonPositioning = false;
        }
    }

    private void HideButtonCore()
    {
        _focusLossTimer.Stop();
        _mouseHook.SetButtonRegion(null);
        if (_buttonWindow?.IsVisible == true)
        {
            _buttonWindow.Hide();
        }
    }

    private void OnFocusLossTick(object? sender, EventArgs e)
    {
        if (!_enabled || _exiting || _pendingTarget is null || _buttonWindow?.IsVisible != true)
        {
            _focusLossTimer.Stop();
            return;
        }

        if (!WindowInspector.IsSourceStillForeground(_pendingTarget))
        {
            InvalidateInteractions();
            _pendingTarget = null;
            HideButtonCore();
        }
    }

    // ---------------------------------------------------------------------
    // Capture and validation.
    // ---------------------------------------------------------------------

    private async Task CaptureAndTranslateAsync(TargetWindowInfo target, int epoch, CancellationTokenSource cts)
    {
        try
        {
            var result = await _captures.CaptureAsync(target, cts.Token);
            var failure = string.IsNullOrEmpty(result.ErrorMessage) ? string.Empty : $" error={result.ErrorMessage}";
            Diagnostics.Log($"capture finished: status={result.Status} chars={(result.Text ?? string.Empty).Length} clipboardWarning={result.ClipboardWarning is not null}{failure}");
            if (_exiting || !_enabled || epoch != _epoch)
            {
                return;
            }

            switch (result.Status)
            {
                case CaptureStatus.Cancelled:
                    return;
                case CaptureStatus.Password:
                    ShowLocalError("无法读取密码框中的内容", new PointAnchor(target.Anchor.X, target.Anchor.Y));
                    return;
                case CaptureStatus.Failed:
                    ShowLocalError(result.ErrorMessage ?? "取词失败，请重试", new PointAnchor(target.Anchor.X, target.Anchor.Y));
                    return;
            }

            var text = (result.Text ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                ShowLocalError("未取到可翻译的文字", new PointAnchor(target.Anchor.X, target.Anchor.Y));
                return;
            }

            if (text.Length > _maxChars)
            {
                ShowLocalError(
                    $"所选文字过长（{text.Length:N0} > {_maxChars:N0} 字符）",
                    new PointAnchor(target.Anchor.X, target.Anchor.Y));
                return;
            }

            if (!ContainsAsciiLatin(text))
            {
                ShowLocalError("所选内容不含英文", new PointAnchor(target.Anchor.X, target.Anchor.Y));
                return;
            }

            if (!WindowInspector.IsSourceStillForeground(target))
            {
                ShowLocalError("源窗口已失去焦点，已取消翻译", new PointAnchor(target.Anchor.X, target.Anchor.Y));
                return;
            }

            StartNewTranslation(text, result.ClipboardWarning, new PointAnchor(target.Anchor.X, target.Anchor.Y));
            Diagnostics.Log($"translation displayed and request queued: chars={text.Length} process={target.ProcessName}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException) when (_exiting)
        {
        }
        catch (Exception exception)
        {
            if (!_exiting)
            {
                Diagnostics.LogException("selection capture", exception);
                if (epoch == _epoch && _enabled)
                {
                    ShowLocalError("取词失败，请重试", new PointAnchor(target.Anchor.X, target.Anchor.Y));
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_captureCts, cts))
            {
                _captureCts = null;
            }

            cts.Dispose();
        }
    }

    private static bool ContainsAsciiLatin(string text)
    {
        foreach (var character in text)
        {
            if (char.IsAsciiLetter(character))
            {
                return true;
            }
        }

        return false;
    }

    // ---------------------------------------------------------------------
    // Local error toast.
    // ---------------------------------------------------------------------

    private void ShowLocalError(string message, PointAnchor anchor)
    {
        if (!_enabled || _exiting)
        {
            return;
        }

        ShowToast(message, anchor);
    }

    private void ShowToast(string message, PointAnchor anchor)
    {
        try
        {
            if (_toastWindow is null)
            {
                _toastWindow = new ErrorToastWindow(ThemePalette.Current());
                _toastWindow.SizeChanged += (_, _) => ScheduleToastPosition();
                _toastWindow.DpiChanged += (_, _) => ScheduleToastPosition();
            }

            _toastAnchor = anchor;
            _toastWindow.SetMessage(message);
            _toastWindow.Opacity = 0;
            if (!_toastWindow.IsVisible)
            {
                _toastWindow.Show();
            }

            _toastWindow.UpdateLayout();
            PositionToastNow();
            _toastWindow.Opacity = 1;
            _toastTimer.Stop();
            _toastTimer.Start();
        }
        catch (Exception exception)
        {
            Diagnostics.LogException("show error toast", exception);
            HideToast();
        }
    }

    private void ScheduleToastPosition()
    {
        if (_exiting) return;
        _toastPosition.Schedule(() =>
        {
            if (_toastWindow?.IsVisible == true) PositionToastNow();
        });
    }

    private void PositionToastNow()
    {
        var window = _toastWindow;
        if (window is null || !window.IsVisible || _toastPositioning)
        {
            return;
        }

        _toastPositioning = true;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            var layout = MonitorLayout.ForPoint(new POINT(_toastAnchor.X, _toastAnchor.Y));
            var (x, y) = WindowPlacement.NearAnchor(
                rect,
                new POINT(_toastAnchor.X, _toastAnchor.Y),
                layout,
                gapDip: 12.0,
                ShadowMarginDip,
                edgeDip: 6.0);
            if (rect.Left != x || rect.Top != y)
            {
                WindowPlacement.MoveWithoutActivation(hwnd, x, y);
            }
        }
        finally
        {
            _toastPositioning = false;
        }
    }

    private void OnToastTimerTick(object? sender, EventArgs e)
    {
        HideToast();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        if (_toastWindow?.IsVisible == true)
        {
            _toastWindow.Hide();
        }
    }

    // ---------------------------------------------------------------------
    // Translation float and Host request state.
    // ---------------------------------------------------------------------

    private void StartNewTranslation(string text, string? clipboardWarning, PointAnchor anchor)
    {
        var id = Guid.NewGuid().ToString("D");

        // Replace any previous window but do not send cancel for it: the old
        // session stays with the Host and its late messages become stale by id.
        CloseFloatInternal();
        _pending = false;
        _currentId = id;
        _pending = true;
        _currentSource = text;
        _floatAnchor = anchor;
        _floatUserMoved = false;

        var window = new TranslationWindow(ThemePalette.Current(), text, clipboardWarning);
        window.CopyRequested += () => OnCopyRequested(window);
        window.RetryRequested += () => OnRetryRequested(window);
        window.CloseRequested += () => OnCloseRequested(window);
        window.UserMoved += () => OnFloatUserMoved(window);
        window.SizeChanged += (_, _) => OnFloatLayoutInvalidated(window);
        window.DpiChanged += (_, _) => OnFloatLayoutInvalidated(window);
        window.Closed += (_, _) => OnFloatClosed(window);
        _floatWindow = window;

        QueueSend(new { type = "translate", id, text });
        ShowFloat(window);
    }

    private void ShowFloat(TranslationWindow window)
    {
        try
        {
            window.Opacity = 0;
            window.Show();
            PositionFloatNow();
            window.Opacity = 1;
            window.FocusInitial();
            ScheduleFloatPosition();
        }
        catch (Exception exception)
        {
            Diagnostics.LogException("show translation window", exception);
            if (ReferenceEquals(_floatWindow, window))
            {
                CloseCurrentTranslation(sendCancel: true);
            }
        }
    }

    private void OnFloatLayoutInvalidated(TranslationWindow window)
    {
        if (!ReferenceEquals(_floatWindow, window) || window.IsUserDragging || _exiting)
        {
            return;
        }

        ScheduleFloatPosition();
    }

    private void ScheduleFloatPosition()
    {
        if (_exiting) return;
        _floatPosition.Schedule(PositionFloatNow);
    }

    private void PositionFloatNow()
    {
        var window = _floatWindow;
        if (window is null || !window.IsVisible || window.IsUserDragging || _floatPositioning || _exiting)
        {
            return;
        }

        _floatPositioning = true;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            var layout = _floatUserMoved
                ? MonitorLayout.ForRect(rect)
                : MonitorLayout.ForPoint(new POINT(_floatAnchor.X, _floatAnchor.Y));

            // Keep the card within the current work area even on unusually small
            // displays. On normal monitors these limits are exactly 408 x 520 DIP.
            var workWidthDip = layout.Work.Width * 96.0 / layout.Dpi;
            var workHeightDip = layout.Work.Height * 96.0 / layout.Dpi;
            var maxWidth = Math.Clamp(workWidthDip - 8.0, 240.0, 408.0);
            var maxHeight = Math.Clamp(workHeightDip - 8.0, 112.0, 520.0);
            var limitsChanged = false;
            if (Math.Abs(window.Width - maxWidth) > 0.1)
            {
                window.Width = maxWidth;
                limitsChanged = true;
            }

            if (Math.Abs(window.MaxHeight - maxHeight) > 0.1)
            {
                window.MinHeight = Math.Min(132.0, maxHeight);
                window.MaxHeight = maxHeight;
                limitsChanged = true;
            }

            if (limitsChanged)
            {
                window.UpdateLayout();
                if (!NativeMethods.GetWindowRect(hwnd, out rect) || rect.Width <= 0 || rect.Height <= 0)
                {
                    return;
                }
            }

            int x;
            int y;
            if (_floatUserMoved)
            {
                (x, y) = WindowPlacement.ClampTopLeft(rect, _floatUserLeft, _floatUserTop, layout, edgeDip: 4.0);
            }
            else
            {
                (x, y) = WindowPlacement.NearAnchor(
                    rect,
                    new POINT(_floatAnchor.X, _floatAnchor.Y),
                    layout,
                    FloatGapDip,
                    ShadowMarginDip,
                    edgeDip: 4.0);
            }

            if (rect.Left != x || rect.Top != y)
            {
                WindowPlacement.MoveWithoutActivation(hwnd, x, y);
            }
        }
        finally
        {
            _floatPositioning = false;
        }
    }

    private void OnFloatUserMoved(TranslationWindow window)
    {
        if (!ReferenceEquals(_floatWindow, window) || _exiting)
        {
            return;
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            _floatUserLeft = rect.Left;
            _floatUserTop = rect.Top;
            _floatUserMoved = true;
        }

        PositionFloatNow();
    }

    private void OnCopyRequested(TranslationWindow window)
    {
        if (!ReferenceEquals(_floatWindow, window) || window.Phase != TranslationUiPhase.Done)
        {
            return;
        }

        var text = window.ResultText;
        if (text.Length == 0)
        {
            return;
        }

        var success = ClipboardWriter.TrySetText(text, out var error);
        if (!success && error.Length > 0)
        {
            Diagnostics.Log("copy translation failed: " + error);
        }

        window.ShowCopyFeedback(success);
    }

    private void OnRetryRequested(TranslationWindow window)
    {
        if (!ReferenceEquals(_floatWindow, window)
            || window.Phase != TranslationUiPhase.Error
            || !window.Retryable
            || _pending
            || _currentId is null
            || !_enabled
            || _exiting)
        {
            return;
        }

        _pending = true;
        window.ShowPreparing();
        ScheduleFloatPosition();
        QueueSend(new { type = "retry", id = _currentId });
    }

    private void OnCloseRequested(TranslationWindow window)
    {
        if (!ReferenceEquals(_floatWindow, window))
        {
            return;
        }

        CloseCurrentTranslation(sendCancel: true);
    }

    private void OnFloatClosed(TranslationWindow window)
    {
        if (ReferenceEquals(_floatWindow, window))
        {
            _floatWindow = null;
            _pending = false;
            _currentId = null;
            _currentSource = string.Empty;
        }
    }

    private void CloseCurrentTranslation(bool sendCancel)
    {
        var pending = _pending;
        var id = _currentId;
        _pending = false;
        _currentId = null;
        _currentSource = string.Empty;

        if (sendCancel && pending && id is not null && !_exiting)
        {
            QueueSend(new { type = "cancel", id });
        }

        CloseFloatInternal();
    }

    private void CloseFloatInternal()
    {
        var window = _floatWindow;
        _floatWindow = null;
        if (window is not null)
        {
            window.AllowClose = true;
            try
            {
                window.Close();
            }
            catch (Exception exception)
            {
                Diagnostics.LogException("close translation window", exception);
            }
        }
    }

    // ---------------------------------------------------------------------
    // Shutdown.
    // ---------------------------------------------------------------------

    /// <summary>Thread-safe exit request used by pipe EOF, pipe errors, and App startup.</summary>
    public void RequestExit(string reason)
    {
        if (Interlocked.Exchange(ref _shutdownRequested, 1) != 0)
        {
            return;
        }

        Diagnostics.Log("shutting down (" + reason + ")");

        // Watchdog: a helper whose UI thread is wedged still must not outlive its Host.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(2400)).ConfigureAwait(false);
            try
            {
                Environment.Exit(0);
            }
            catch
            {
            }
        });

        try
        {
            if (_dispatcher.CheckAccess())
            {
                ShutdownApplication();
            }
            else
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(ShutdownApplication));
            }
        }
        catch (Exception exception)
        {
            Diagnostics.LogException("request exit", exception);
            Environment.Exit(0);
        }
    }

    private static void ShutdownApplication()
    {
        try
        {
            Application.Current?.Shutdown(0);
        }
        catch
        {
            Environment.Exit(0);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _exiting = true;
        try
        {
            _lifetime.Cancel();
        }
        catch
        {
        }

        _epoch++;
        _focusLossTimer.Stop();
        _toastTimer.Stop();
        CancelPreflight();
        CancelCapture();

        _mouseHook.GestureDetected -= OnGestureFromHook;
        _mouseHook.PointerInterrupted -= OnPointerInterruptedFromHook;
        _mouseHook.SetButtonRegion(null);
        _mouseHook.Dispose();

        _pendingTarget = null;
        CloseCurrentTranslation(sendCancel: false);

        if (_toastWindow is not null)
        {
            try
            {
                _toastWindow.Close();
            }
            catch
            {
            }

            _toastWindow = null;
        }

        if (_buttonWindow is not null)
        {
            try
            {
                _buttonWindow.Close();
            }
            catch
            {
            }

            _buttonWindow = null;
        }

        // Let an already-injected Ctrl+C finish restoring the clipboard first.
        _captures.Dispose();
        _pipe.LineReceived -= OnPipeLineFromWorker;
        _pipe.Disconnected -= OnPipeDisconnectedFromWorker;
        _pipe.Dispose();
        _lifetime.Dispose();
    }

    /// <summary>A plain physical-pixel point that does not alias a Win32 struct.</summary>
    /// <summary>Coalesces repeated Loaded-priority placement requests into one pending callback.</summary>
    private sealed class CoalescedUiAction
    {
        private readonly Dispatcher _dispatcher;
        private bool _pending;

        public CoalescedUiAction(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
        }

        public void Schedule(Action action)
        {
            if (_pending) return;
            _pending = true;
            _dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                _pending = false;
                action();
            }));
        }
    }

    private readonly record struct PointAnchor(int X, int Y);
}
