using DshSelectionHelper.Native;
using DshSelectionHelper.Core;

namespace DshSelectionHelper.Services;

/// <summary>
/// The one selection pipeline used by every app. It reads the current selection
/// with a temporary copy shortcut, then falls back to UI Automation when the
/// copy route yields no text. A gate serializes clipboard transactions so two
/// captures cannot interleave backup/restore and corrupt the user's clipboard.
/// </summary>
internal sealed class SelectionCaptureService : IDisposable
{
    private static readonly TimeSpan SelectionSettleDelay = TimeSpan.FromMilliseconds(45);
    private static readonly TimeSpan UiaReadTimeout = TimeSpan.FromMilliseconds(700);

    private readonly SemaphoreSlim _clipboardGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<TargetWindowInfo, CancellationToken, Task<CaptureResult>> _readClipboard;
    private readonly Func<TargetWindowInfo, CancellationToken, Task<CaptureResult>> _readUia;
    private int _disposed;

    public SelectionCaptureService()
    {
        _readClipboard = (target, token) => CaptureViaClipboardAsync(target, token);
        _readUia = CaptureViaUiaAsync;
    }

    /// <summary>Test seam: run the same ordering with deterministic read stages.</summary>
    internal SelectionCaptureService(
        Func<TargetWindowInfo, CancellationToken, Task<CaptureResult>> readClipboard,
        Func<TargetWindowInfo, CancellationToken, Task<CaptureResult>> readUia)
    {
        _readClipboard = readClipboard;
        _readUia = readUia;
    }

    /// <summary>
    /// Reads one candidate selection after the mouse gesture has finished.
    /// Clipboard is the primary route for every app. Only when it produces no
    /// text do we try UI Automation, whose selection support varies by provider.
    /// </summary>
    public async Task<CaptureResult> CaptureAsync(TargetWindowInfo target, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;

        try
        {
            // Give the target app time to commit the selection after mouse-up.
            await Task.Delay(SelectionSettleDelay, token).ConfigureAwait(false);

            var clipboard = await _readClipboard(target, token).ConfigureAwait(false);
            if (clipboard.Status != CaptureStatus.Failed)
            {
                return clipboard;
            }

            if (token.IsCancellationRequested)
            {
                return CaptureResult.Cancelled();
            }

            Diagnostics.Log("capture: clipboard found no text; trying UIA");
            var uia = await _readUia(target, token).ConfigureAwait(false);
            if (uia.Status == CaptureStatus.Failed)
            {
                return clipboard;
            }

            if (uia.Status == CaptureStatus.Success && clipboard.ClipboardWarning is not null)
            {
                return uia with { ClipboardWarning = clipboard.ClipboardWarning };
            }

            return uia;
        }
        catch (OperationCanceledException)
        {
            return CaptureResult.Cancelled();
        }
    }

    private async Task<CaptureResult> CaptureViaClipboardAsync(
        TargetWindowInfo target, CancellationToken token)
    {
        try
        {
            await _clipboardGate.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return CaptureResult.Cancelled();
        }

        try
        {
            if (token.IsCancellationRequested)
            {
                return CaptureResult.Cancelled();
            }

            return await ClipboardSelectionReader.TryReadAsync(target, token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Diagnostics.LogException("clipboard capture", exception);
            return CaptureResult.Failed("取词失败，请重试");
        }
        finally
        {
            _clipboardGate.Release();
        }
    }

    private static async Task<CaptureResult> CaptureViaUiaAsync(
        TargetWindowInfo target, CancellationToken token)
    {
        try
        {
            var read = await TryReadUiaSelectionAsync(target.Anchor, UiaReadTimeout, token).ConfigureAwait(false);
            if (read is null)
            {
                Diagnostics.Log("capture: UIA timed out");
                return CaptureResult.Failed("读取选区超时");
            }

            if (read.Kind == UiaReadKind.Password)
            {
                return CaptureResult.Password();
            }

            if (read.Kind == UiaReadKind.Text && !string.IsNullOrWhiteSpace(read.Text))
            {
                Diagnostics.Log($"capture: source=uia chars={read.Text.Length}");
                return CaptureResult.Success(read.Text);
            }

            return CaptureResult.Failed("未从辅助功能接口读到选区文字。");
        }
        catch (OperationCanceledException)
        {
            return CaptureResult.Cancelled();
        }
    }

    /// <summary>Runs one UIA read off the UI thread; null means its timeout elapsed.</summary>
    private static async Task<UiaReadResult?> TryReadUiaSelectionAsync(
        POINT point, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var readTask = Task.Run(() => UiaTextReader.ReadSelectionCore(point), CancellationToken.None);
        try
        {
            return await readTask.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A hung provider must not block the UIA fallback.
            return null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _shutdown.Cancel();
        }
        catch
        {
        }

        // If a fallback has already injected Ctrl+C, let it finish restoring the
        // clipboard before the process is allowed to exit.
        var acquired = false;
        try
        {
            acquired = _clipboardGate.Wait(1100);
        }
        catch
        {
        }

        if (acquired)
        {
            _clipboardGate.Release();
        }

        _shutdown.Dispose();
    }
}
