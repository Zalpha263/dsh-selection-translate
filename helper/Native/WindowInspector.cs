using System.Diagnostics;
using System.IO;
using System.Text;

namespace DshSelectionHelper.Native;

internal sealed record TargetWindowInfo(
    IntPtr Root,
    IntPtr UnderPoint,
    uint ProcessId,
    string RootClass,
    string PointClass,
    string ProcessName,
    bool IsTerminal,
    POINT Anchor);

/// <summary>
/// Fast Win32 classification for a release point. It never reads clipboard or
/// selected text and is safe to call from the UI thread.
/// </summary>
internal static class WindowInspector
{
    // Top-level surfaces that are desktop/taskbar chrome rather than document windows.
    private static readonly HashSet<string> BlockedRootClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "MultitaskingViewFrame",
        "ForegroundStaging",
        "TaskListThumbnailWnd",
        "XamlExplorerHostIslandWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "Shell_InputSwitchTopLevelWindow"
    };

    private static readonly HashSet<string> BlockedShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost",
        "SearchHost",
        "SearchApp",
        "ShellExperienceHost",
        "LockApp",
        "TextInputHost"
    };

    // Adobe's PDF reader does not provide a usable UIA TextPattern selection;
    // its native Copy path is the correct source. Chromium PDF viewers expose a
    // TextPattern, but its range endpoints can drift after PDF line normalization.
    private static readonly HashSet<string> ClipboardFirstPdfReaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Acrobat",
        "AcroRd32",
        "AcrobatReader"
    };

    private static readonly HashSet<string> ClipboardFirstChromium = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge",
        "chrome",
        "chromium"
    };

    // Steam's CEF page can time out the first UIA selection read and then
    // report an actually selected range as empty. Do not trust UIA there; the
    // clipboard Ctrl+C path succeeds on the highlighted page text.
    private static readonly HashSet<string> ClipboardFirstSteam = new(StringComparer.OrdinalIgnoreCase)
    {
        "steamwebhelper",
        "steam"
    };

    private static readonly HashSet<string> TerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal",
        "WindowsTerminalPreview",
        "OpenConsole",
        "conhost",
        "mintty",
        "wezterm-gui",
        "wezterm",
        "alacritty",
        "kitty",
        "hyper",
        "Tabby",
        "ConEmu",
        "ConEmu64",
        "Cmder",
        "rio",
        "FluidTerminal"
    };

    private static readonly HashSet<string> TerminalClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "CASCADIA_HOSTING_WINDOW_CLASS",
        "ConsoleWindowClass",
        "VirtualConsoleClass"
    };

    public static bool TryDescribeTarget(POINT point, out TargetWindowInfo? target, out string reason)
    {
        target = null;
        var under = NativeMethods.WindowFromPoint(point);
        if (under == IntPtr.Zero)
        {
            reason = "no-window";
            return false;
        }

        var root = NativeMethods.GetAncestor(under, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero)
        {
            root = under;
        }

        NativeMethods.GetWindowThreadProcessId(under, out var underPid);
        NativeMethods.GetWindowThreadProcessId(root, out var rootPid);
        var currentPid = NativeMethods.GetCurrentProcessId();
        if (underPid == currentPid || rootPid == currentPid)
        {
            reason = "own-process";
            return false;
        }

        if (!NativeMethods.IsWindowVisible(root) || NativeMethods.IsIconic(root))
        {
            reason = "not-visible";
            return false;
        }

        var rootClass = GetClassName(root);
        var pointClass = GetClassName(under);
        if (IsBlockedRootClass(rootClass))
        {
            reason = "desktop-or-taskbar";
            return false;
        }

        var processName = TryGetProcessName(rootPid);
        if (processName.Length > 0 && BlockedShellProcesses.Contains(processName))
        {
            reason = "shell-surface";
            return false;
        }

        var foreground = NativeMethods.GetForegroundWindow();
        if (!IsForegroundFor(root, rootPid, foreground))
        {
            reason = "not-foreground";
            return false;
        }

        var isTerminal = IsTerminal(processName, rootClass, pointClass);
        target = new TargetWindowInfo(
            root,
            under,
            rootPid,
            rootClass,
            pointClass,
            processName,
            isTerminal,
            point);
        reason = string.Empty;
        return true;
    }

    public static bool IsSourceStillForeground(TargetWindowInfo target)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero || !NativeMethods.IsWindow(foreground))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(foreground, out var foregroundPid);
        if (foregroundPid == NativeMethods.GetCurrentProcessId())
        {
            return false;
        }

        if (!NativeMethods.IsWindow(target.Root))
        {
            return false;
        }

        return IsForegroundFor(target.Root, target.ProcessId, foreground);
    }

    /// <summary>Win32 password-box heuristic used in addition to UIA IsPassword.</summary>
    public static bool IsPasswordFieldAt(POINT point)
    {
        var hwnd = NativeMethods.WindowFromPoint(point);
        for (var depth = 0; depth < 10 && hwnd != IntPtr.Zero; depth++)
        {
            var className = GetClassName(hwnd);
            if (className.Contains("edit", StringComparison.OrdinalIgnoreCase))
            {
                var style = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_STYLE).ToInt64();
                if ((style & NativeMethods.ES_PASSWORD) != 0)
                {
                    return true;
                }
            }

            var parent = NativeMethods.GetParent(hwnd);
            if (parent == IntPtr.Zero || parent == hwnd)
            {
                break;
            }

            hwnd = parent;
        }

        return false;
    }

    /// <summary>
    /// PDF selections whose native copy text must take priority over UIA:
    /// Chromium's PDF TextPattern range is boundary-drifted, and Adobe's PDF
    /// reader relies on its clipboard path for selected text.
    /// </summary>
    public static bool ShouldUseClipboardFirst(TargetWindowInfo target)
    {
        if (ClipboardFirstPdfReaders.Contains(target.ProcessName)
            || ClipboardFirstSteam.Contains(target.ProcessName))
        {
            return true;
        }

        if (!ClipboardFirstChromium.Contains(target.ProcessName))
        {
            return false;
        }

        var title = new StringBuilder(512);
        var length = NativeMethods.GetWindowTextW(target.Root, title, title.Capacity);
        return length > 0 && title.ToString(0, Math.Min(length, title.Length))
            .Contains(".pdf", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetClassName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(256);
        var length = NativeMethods.GetClassNameW(hwnd, builder, builder.Capacity);
        return length > 0 ? builder.ToString(0, length) : string.Empty;
    }

    private static bool IsForegroundFor(IntPtr root, uint rootPid, IntPtr foreground)
    {
        if (foreground == IntPtr.Zero || !NativeMethods.IsWindow(foreground))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(foreground, out var foregroundPid);
        if (foregroundPid == NativeMethods.GetCurrentProcessId())
        {
            return false;
        }

        if (foreground == root)
        {
            return true;
        }

        var foregroundRoot = NativeMethods.GetAncestor(foreground, NativeMethods.GA_ROOT);
        if (foregroundRoot == root)
        {
            return true;
        }

        // An owned popup can be foreground while its owner is the selection source.
        // An unrelated top-level window of the same process must NOT count as the
        // source still being foreground.
        return NativeMethods.GetWindow(foreground, NativeMethods.GW_OWNER) == root;
    }

    private static bool IsBlockedRootClass(string className)
    {
        return BlockedRootClasses.Contains(className)
            || className.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTerminal(string processName, string rootClass, string pointClass)
    {
        return (processName.Length > 0 && TerminalProcesses.Contains(processName))
            || TerminalClasses.Contains(rootClass)
            || TerminalClasses.Contains(pointClass);
    }

    private static string TryGetProcessName(uint processId)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (handle != IntPtr.Zero)
        {
            try
            {
                var buffer = new StringBuilder(1024);
                uint length = (uint)buffer.Capacity;
                if (NativeMethods.QueryFullProcessImageNameW(handle, 0, buffer, ref length) && length > 0)
                {
                    return Path.GetFileNameWithoutExtension(buffer.ToString(0, (int)length));
                }
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        try
        {
            using var process = Process.GetProcessById(unchecked((int)processId));
            return process.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
