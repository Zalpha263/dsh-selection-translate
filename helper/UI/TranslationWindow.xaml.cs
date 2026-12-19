using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DshSelectionHelper.Native;

namespace DshSelectionHelper.UI;

internal enum TranslationUiPhase
{
    Preparing,
    Translating,
    Done,
    Error
}

internal partial class TranslationWindow : Window
{
    private readonly StringBuilder _result = new();
    private DispatcherTimer? _copyFeedbackTimer;
    private DoubleAnimation? _activityAnimation;
    private bool _retryable;
    private bool _allowClose;

    public TranslationWindow(ThemePalette palette, string sourceText, string? clipboardWarning)
    {
        InitializeComponent();
        palette.ApplyTo(this);
        CardShadow.Color = palette.ShadowColor;
        CardShadow.Opacity = palette.ShadowOpacity;
        OriginalBox.Text = sourceText;
        if (!string.IsNullOrWhiteSpace(clipboardWarning))
        {
            WarningText.Text = "提示：" + clipboardWarning;
            WarningBorder.Visibility = Visibility.Visible;
        }

        Phase = TranslationUiPhase.Preparing;
        SourceInitialized += OnSourceInitialized;
        Render();
    }

    public event Action? CopyRequested;
    public event Action? RetryRequested;
    public event Action? CloseRequested;
    public event Action? UserMoved;

    public TranslationUiPhase Phase { get; private set; }
    public bool Retryable => _retryable;
    public bool AllowClose { get => _allowClose; set => _allowClose = value; }
    public bool IsUserDragging { get; private set; }
    public string ResultText => _result.ToString();

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
    }

    public void ShowPreparing()
    {
        Phase = TranslationUiPhase.Preparing;
        _retryable = false;
        _result.Clear();
        ResultBox.Clear();
        ResetCopyButton();
        Render();
    }

    public void SetPhase(TranslationUiPhase phase)
    {
        if (phase is not (TranslationUiPhase.Preparing or TranslationUiPhase.Translating))
        {
            return;
        }

        if (Phase is TranslationUiPhase.Preparing or TranslationUiPhase.Translating)
        {
            Phase = phase;
            Render();
        }
    }

    public void AppendDelta(string delta)
    {
        if (Phase is not (TranslationUiPhase.Preparing or TranslationUiPhase.Translating))
        {
            return;
        }

        Phase = TranslationUiPhase.Translating;
        if (delta.Length > 0)
        {
            _result.Append(delta);
            ResultBox.AppendText(delta);
        }

        Render();
    }

    public void ShowDone(string fullText)
    {
        Phase = TranslationUiPhase.Done;
        _retryable = false;
        _result.Clear();
        _result.Append(fullText);
        ResultBox.Text = fullText;
        Render();
    }

    public void ShowError(string message, bool retryable)
    {
        Phase = TranslationUiPhase.Error;
        _retryable = retryable;
        ErrorText.Text = string.IsNullOrWhiteSpace(message) ? "翻译失败，请稍后重试。" : message.Trim();
        Render();
    }

    public void ShowCopyFeedback(bool success)
    {
        if (Phase != TranslationUiPhase.Done)
        {
            return;
        }

        if (_copyFeedbackTimer is null)
        {
            _copyFeedbackTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _copyFeedbackTimer.Tick += OnCopyFeedbackTick;
        }

        _copyFeedbackTimer.Stop();
        CopyButton.Content = success ? "已复制" : "复制失败";
        CopyButton.ToolTip = success ? "译文已复制到剪贴板" : "剪贴板正被占用，请重试";
        _copyFeedbackTimer.Interval = success ? TimeSpan.FromMilliseconds(1400) : TimeSpan.FromMilliseconds(2200);
        _copyFeedbackTimer.Start();
    }

    private void OnCopyFeedbackTick(object? sender, EventArgs e)
    {
        _copyFeedbackTimer?.Stop();
        ResetCopyButton();
    }

    private void ResetCopyButton()
    {
        _copyFeedbackTimer?.Stop();
        CopyButton.Content = "复制";
        CopyButton.ToolTip = "复制译文";
    }

    public void FocusInitial()
    {
        Activate();
        ResultBox.Focus();
        Keyboard.Focus(ResultBox);
    }

    private void Render()
    {
        var pending = Phase is TranslationUiPhase.Preparing or TranslationUiPhase.Translating;
        var error = Phase == TranslationUiPhase.Error;
        var result = _result.ToString();

        StatusRow.Visibility = pending || error ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        ActivityTrack.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = Phase switch
        {
            TranslationUiPhase.Preparing => "正在准备…",
            TranslationUiPhase.Translating => "正在翻译…",
            _ => string.Empty
        };

        if (pending)
        {
            StartActivityAnimation();
        }
        else
        {
            StopActivityAnimation();
        }

        var showResultSurface = pending || result.Length > 0 || Phase == TranslationUiPhase.Done;
        ResultSurface.Visibility = showResultSurface ? Visibility.Visible : Visibility.Collapsed;
        ResultPlaceholder.Visibility = showResultSurface && result.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultPlaceholder.Text = Phase switch
        {
            TranslationUiPhase.Preparing => "正在读取原文并准备翻译…",
            TranslationUiPhase.Translating => "正在生成译文…",
            TranslationUiPhase.Done => "译文为空",
            _ => string.Empty
        };

        CopyButton.IsEnabled = Phase == TranslationUiPhase.Done && result.Length > 0;
        RetryButton.IsEnabled = error && _retryable;
        RetryButton.ToolTip = error && !_retryable ? "该错误无法重试" : "重试翻译";
        OriginalPanel.Visibility = OriginalToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StartActivityAnimation()
    {
        if (_activityAnimation is not null)
        {
            return;
        }

        var end = ActivityTrack.ActualWidth > 20 ? ActivityTrack.ActualWidth + 4 : 320;
        _activityAnimation = new DoubleAnimation
        {
            From = -56,
            To = end,
            Duration = TimeSpan.FromMilliseconds(1250),
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        ActivityShift.BeginAnimation(TranslateTransform.XProperty, _activityAnimation);
    }

    private void StopActivityAnimation()
    {
        if (_activityAnimation is null)
        {
            return;
        }

        ActivityShift.BeginAnimation(TranslateTransform.XProperty, null);
        ActivityShift.X = -52;
        _activityAnimation = null;
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        if (IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        e.Handled = true;
        if (e.ClickCount > 1)
        {
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        IsUserDragging = true;
        try
        {
            // Start the native caption move loop ourselves; this does not rely
            // on Window.DragMove() or on WPF's activation bookkeeping.
            NativeMethods.ReleaseCapture();
            NativeMethods.SendMessageW(hwnd, NativeMethods.WM_NCLBUTTONDOWN, new IntPtr(NativeMethods.HTCAPTION), IntPtr.Zero);
        }
        finally
        {
            IsUserDragging = false;
        }

        UserMoved?.Invoke();
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        for (var depth = 0; depth < 16 && source is not null; depth++)
        {
            if (source is ButtonBase)
            {
                return true;
            }

            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }

        return false;
    }

    private void OnOriginalToggleChanged(object sender, RoutedEventArgs e)
    {
        var expanded = OriginalToggle.IsChecked == true;
        OriginalPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        OriginalChevronRotate.Angle = expanded ? 90 : 0;
        OriginalToggleText.Text = expanded ? "收起原文" : "查看原文";
        if (expanded)
        {
            // The toggle stays in the header; bring the revealed original panel
            // into view instead of leaving it below a scrolled viewport.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => OriginalPanel.BringIntoView()));
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (CopyButton.IsEnabled)
        {
            CopyRequested?.Invoke();
        }
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if (RetryButton.IsEnabled)
        {
            RetryRequested?.Invoke();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseRequested?.Invoke();
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            CloseRequested?.Invoke();
        }
    }
}
