using DshSelectionHelper.Native;
using DshSelectionHelper.Core;

namespace DshSelectionHelper.Services;

/// <summary>
/// Tries UIA first with a hard wall-clock bound, then safely degrades to the
/// clipboard copy fallback. A single gate serializes clipboard mutations so two
/// captures can never interleave backup/restore and destroy the user's clipboard.
/// </summary>
internal sealed class SelectionCaptureService : IDisposable
{
    private static readonly TimeSpan UiaExtractionTimeout = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan UiaCheckTimeout = TimeSpan.FromMilliseconds(420);
    private static readonly TimeSpan SelectionSettleTimeout = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan SelectionSettleInterval = TimeSpan.FromMilliseconds(60);

    private readonly SemaphoreSlim _clipboardGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private int _disposed;

    /// <summary>
    /// Decide whether a gesture actually produced a text selection before showing
    /// the Translate button. Unknown UIA providers remain candidates so clipboard-
    /// fallback apps do not regress; a provider that answers empty is respected.
    /// </summary>
    public async Task<bool> HasTextSelectionAsync(POINT point, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var started = Environment.TickCount64;
        var attempts = 0;
        while (!linked.IsCancellationRequested)
        {
            attempts++;
            var read = await TryReadUiaSelectionAsync(point, UiaCheckTimeout, linked.Token).ConfigureAwait(false);
            if (read is null) return true; // A slow provider is not proof of an empty selection.
            if (read.Kind == UiaReadKind.Text && !string.IsNullOrWhiteSpace(read.Text))
            {
                if (attempts > 1) Diagnostics.Log($"selection check: text after attempts={attempts}");
                return true;
            }
            if (read.Kind == UiaReadKind.Unavailable) return true;
            if (read.Kind == UiaReadKind.Password) return false;

            // Chromium can publish the just-made selection to UIA a little late
            // (observed in its DSH input field). Retry briefly instead of losing
            // a valid drag on the first empty answer.
            if (Environment.TickCount64 - started >= SelectionSettleTimeout.TotalMilliseconds) break;
            await Task.Delay(SelectionSettleInterval, linked.Token).ConfigureAwait(false);
        }

        Diagnostics.Log($"selection check: empty after attempts={attempts}");
        return false;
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
            // A hung provider must not block retry or the clipboard fallback.
            return null;
        }
    }

    public async Task<CaptureResult> CaptureAsync(TargetWindowInfo target, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        var token = linked.Token;

        UiaReadResult? uia = null;
        if (WindowInspector.ShouldUseClipboardFirst(target))
        {
            Diagnostics.Log("capture: clipboard-first for PDF selection");
        }
        else
        {
            try
            {
                uia = await TryReadUiaSelectionAsync(target.Anchor, UiaExtractionTimeout, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return CaptureResult.Cancelled();
            }
        }

        if (uia is not null)
        {
            if (uia.Kind == UiaReadKind.Password)
            {
                return CaptureResult.Password();
            }

            if (uia.Kind == UiaReadKind.Text && !string.IsNullOrWhiteSpace(uia.Text))
            {
                return CaptureResult.Success(uia.Text);
            }
        }

        if (token.IsCancellationRequested)
        {
            return CaptureResult.Cancelled();
        }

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

            return await ClipboardFallbackReader.TryReadAsync(target, token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Diagnostics.LogException("clipboard fallback", exception);
            return CaptureResult.Failed("取词失败，请重试");
        }
        finally
        {
            _clipboardGate.Release();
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
