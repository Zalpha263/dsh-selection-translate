using System.Runtime.InteropServices;
using DshSelectionHelper.Core;
using DshSelectionHelper.Native;

namespace DshSelectionHelper.Services;

/// <summary>
/// Primary selection reader for every app: snapshot the clipboard, synthesize
/// the source application's copy shortcut, wait for the clipboard sequence
/// number to change, read UnicodeText, then restore the snapshot. Once SendInput
/// has been called, cleanup is never cancelled: the clipboard is always restored
/// before another selection attempt or shutdown may proceed.
/// </summary>
internal static class ClipboardSelectionReader
{
    private const int CopyWaitTimeoutMs = 1200;
    private const int CopyWaitIntervalMs = 15;
    private const string RestoreWarning = "原剪贴板未能完整恢复，请检查剪贴板内容";

    private enum ClipboardReadOutcome
    {
        NoText,
        Busy,
        Unreadable,
        Text
    }

    public static async Task<CaptureResult> TryReadAsync(TargetWindowInfo target, CancellationToken cancellationToken)
    {
        if (!WindowInspector.IsSourceStillForeground(target))
        {
            return CaptureResult.Failed("源窗口已失去焦点，请重新选择文字");
        }

        if (!ClipboardSnapshot.TryCapture(out var snapshot, out var backupError))
        {
            return CaptureResult.Failed(backupError);
        }

        using (snapshot!)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return CaptureResult.Cancelled();
            }

            if (!WindowInspector.IsSourceStillForeground(target))
            {
                return CaptureResult.Failed("源窗口已失去焦点，请重新选择文字");
            }

            var beforeSequence = NativeMethods.GetClipboardSequenceNumber();
            if (!CopyShortcutSender.TrySend(target.IsTerminal, out var sendError))
            {
                return CaptureResult.Failed(sendError);
            }

            // From here through restore, cancellation is intentionally ignored.
            var started = Environment.TickCount64;
            var deadline = started + CopyWaitTimeoutMs;
            var changed = false;
            string? text = null;
            var outcome = ClipboardReadOutcome.NoText;
            while (Environment.TickCount64 < deadline)
            {
                if (NativeMethods.GetClipboardSequenceNumber() != beforeSequence)
                {
                    changed = true;
                    outcome = TryReadUnicodeText(out text);
                    if (outcome == ClipboardReadOutcome.Text && !string.IsNullOrEmpty(text))
                    {
                        break;
                    }
                }

                // A clipboard change can be EmptyClipboard from the target before
                // it finishes writing (or delayed rendering). Keep polling instead
                // of declaring the selection non-text after the first sequence bump.
                await Task.Delay(CopyWaitIntervalMs).ConfigureAwait(false);
            }

            var restored = snapshot!.TryRestore(out _);
            Diagnostics.Log($"capture: source=clipboard changed={changed} chars={(text ?? string.Empty).Length} read={outcome} restored={restored} skippedFormats={snapshot.SkippedFormatCount} elapsedMs={Environment.TickCount64 - started}");

            var warning = restored && snapshot.SkippedFormatCount == 0 ? null : RestoreWarning;

            if (!string.IsNullOrEmpty(text))
            {
                return warning is null
                    ? CaptureResult.Success(text)
                    : CaptureResult.Success(text, warning);
            }

            if (!restored)
            {
                return CaptureResult.Failed(RestoreWarning);
            }

            if (!changed)
            {
                return CaptureResult.Failed("未能复制所选文字（剪贴板没有变化）", warning);
            }

            return CaptureResult.Failed(
                outcome == ClipboardReadOutcome.Busy
                    ? "剪贴板被占用，读取复制结果失败，请重试"
                    : "未取到文字：所选内容不是可复制的文本",
                warning);
        }
    }

    private static ClipboardReadOutcome TryReadUnicodeText(out string? text)
    {
        text = null;
        if (!NativeMethods.OpenClipboard(IntPtr.Zero))
        {
            return ClipboardReadOutcome.Busy;
        }

        try
        {
            if (!NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_UNICODETEXT))
            {
                return ClipboardReadOutcome.NoText;
            }

            var handle = NativeMethods.GetClipboardData(NativeMethods.CF_UNICODETEXT);
            if (handle == IntPtr.Zero)
            {
                return ClipboardReadOutcome.Unreadable;
            }

            var pointer = NativeMethods.GlobalLock(handle);
            if (pointer == IntPtr.Zero)
            {
                return ClipboardReadOutcome.Unreadable;
            }

            try
            {
                text = Marshal.PtrToStringUni(pointer);
                return string.IsNullOrEmpty(text)
                    ? ClipboardReadOutcome.NoText
                    : ClipboardReadOutcome.Text;
            }
            finally
            {
                NativeMethods.GlobalUnlock(handle);
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }
}

internal static class CopyShortcutSender
{
    public static bool TrySend(bool terminal, out string error)
    {
        error = string.Empty;
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            error = "源窗口已失去焦点，请重新选择文字";
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(foreground, out var foregroundPid);
        if (foregroundPid == NativeMethods.GetCurrentProcessId())
        {
            error = "源窗口已失去焦点，请重新选择文字";
            return false;
        }

        var keys = new List<INPUT>(6);
        AddKey(keys, NativeMethods.VK_CONTROL, keyUp: false);
        if (terminal)
        {
            // Windows Terminal / OpenConsole / conhost: Ctrl+C may interrupt or
            // do nothing depending on selection state; Ctrl+Shift+C is safe copy.
            AddKey(keys, NativeMethods.VK_SHIFT, keyUp: false);
        }

        AddKey(keys, NativeMethods.VK_C, keyUp: false);
        AddKey(keys, NativeMethods.VK_C, keyUp: true);
        if (terminal)
        {
            AddKey(keys, NativeMethods.VK_SHIFT, keyUp: true);
        }

        AddKey(keys, NativeMethods.VK_CONTROL, keyUp: true);

        var inputs = keys.ToArray();
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
        {
            error = sent == 0
                ? "无法发送复制快捷键（源窗口可能以更高权限运行）"
                : "无法完整发送复制快捷键，请重试";
            return false;
        }

        return true;
    }

    private static void AddKey(List<INPUT> keys, ushort virtualKey, bool keyUp)
    {
        keys.Add(new INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            U = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = (ushort)NativeMethods.MapVirtualKeyW(virtualKey, NativeMethods.MAPVK_VK_TO_VSC),
                    dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0,
                    time = 0,
                    dwExtraInfo = 0x44534831
                }
            }
        });
    }
}
