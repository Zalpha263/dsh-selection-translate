using DshSelectionHelper.Native;

namespace DshSelectionHelper.UI;

internal readonly record struct MonitorLayout(RECT Work, uint Dpi)
{
    public static MonitorLayout ForPoint(POINT point)
    {
        var monitor = NativeMethods.MonitorFromPoint(point, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfoW(monitor, ref info))
        {
            return new MonitorLayout(new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 }, 96);
        }

        uint dpi = 96;
        try
        {
            if (NativeMethods.GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX >= 48)
            {
                dpi = dpiX;
            }
        }
        catch
        {
            // Shcore is present on every supported Windows 10/11 machine; keep a safe fallback.
        }

        return new MonitorLayout(info.rcWork, dpi);
    }

    public static MonitorLayout ForRect(RECT rect)
    {
        return ForPoint(new POINT(rect.CenterX, rect.CenterY));
    }
}

/// <summary>
/// All coordinates in this class are physical screen pixels, matching Win32,
/// the low-level mouse hook, and the (PerMonitorV2) monitor work areas.
/// </summary>
internal static class WindowPlacement
{
    public static int DipsToPixels(double dips, uint dpi)
    {
        return (int)Math.Round(dips * dpi / 96.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Positions the visible card beside the anchor, flipping left/above when
    /// needed, then clamping the card to the monitor's work area. The outer
    /// window includes a transparent shadow margin.
    /// </summary>
    public static (int X, int Y) NearAnchor(
        RECT windowRect,
        POINT anchor,
        MonitorLayout layout,
        double gapDip,
        double shadowMarginDip,
        double edgeDip)
    {
        var gap = DipsToPixels(gapDip, layout.Dpi);
        var margin = DipsToPixels(shadowMarginDip, layout.Dpi);
        var edge = DipsToPixels(edgeDip, layout.Dpi);
        var cardWidth = Math.Max(0, windowRect.Width - 2 * margin);
        var cardHeight = Math.Max(0, windowRect.Height - 2 * margin);
        var work = layout.Work;

        var left = anchor.X + gap;
        if (left + cardWidth > work.Right - edge)
        {
            left = anchor.X - gap - cardWidth;
        }

        var minLeft = work.Left + edge;
        var maxLeft = Math.Max(minLeft, work.Right - edge - cardWidth);
        left = Math.Clamp(left, minLeft, maxLeft);

        var top = anchor.Y + gap;
        if (top + cardHeight > work.Bottom - edge)
        {
            top = anchor.Y - gap - cardHeight;
        }

        var minTop = work.Top + edge;
        var maxTop = Math.Max(minTop, work.Bottom - edge - cardHeight);
        top = Math.Clamp(top, minTop, maxTop);

        return (left - margin, top - margin);
    }

    public static (int X, int Y) ClampTopLeft(
        RECT windowRect,
        int preferredX,
        int preferredY,
        MonitorLayout layout,
        double edgeDip)
    {
        var edge = DipsToPixels(edgeDip, layout.Dpi);
        var work = layout.Work;
        var minX = work.Left + edge;
        var maxX = Math.Max(minX, work.Right - edge - windowRect.Width);
        var minY = work.Top + edge;
        var maxY = Math.Max(minY, work.Bottom - edge - windowRect.Height);
        return (Math.Clamp(preferredX, minX, maxX), Math.Clamp(preferredY, minY, maxY));
    }

    public static void MoveWithoutActivation(IntPtr hwnd, int x, int y)
    {
        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            x,
            y,
            0,
            0,
            NativeMethods.SWP_NOSIZE
                | NativeMethods.SWP_NOZORDER
                | NativeMethods.SWP_NOACTIVATE
                | NativeMethods.SWP_NOOWNERZORDER);
    }
}
