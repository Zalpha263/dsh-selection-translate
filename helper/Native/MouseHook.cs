using DshSelectionHelper.Core;
using System.Text;

namespace DshSelectionHelper.Native;

internal sealed class ButtonHitRegion
{
    public ButtonHitRegion(int left, int top, int right, int bottom)
    {
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public int Left { get; }
    public int Top { get; }
    public int Right { get; }
    public int Bottom { get; }

    public bool Contains(POINT point)
    {
        return point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
    }
}

internal enum SelectionGestureKind
{
    Drag,
    DoubleClick,
    TripleClick
}

internal readonly record struct SelectionGesture(
    SelectionGestureKind Kind,
    POINT ReleasePoint,
    int ClickCount,
    long Serial);

/// <summary>
/// Global mouse observer used by the selection helper. Despite the historical
/// class name it does not install a WH_MOUSE_LL hook: it samples the physical
/// button state and cursor position on a small dedicated thread. This works in
/// restricted Hosts where low-level hook callbacks are filtered, and avoids
/// hook-timeout removal. Clicks on the Translate button are handled by the
/// button window's own no-activate mouse events and are ignored here.
/// </summary>
internal sealed class MouseHook : IDisposable
{
    private readonly ButtonHitRegion?[] _buttonRegion = new ButtonHitRegion?[1];
    private Thread? _thread;
    private long _serial;
    private int _disposed;
    private volatile bool _stopping;

    public event Action<SelectionGesture>? GestureDetected;
    public event Action<long>? PointerInterrupted;

    public long CurrentSerial => Interlocked.Read(ref _serial);

    public void SetButtonRegion(ButtonHitRegion? region)
    {
        Volatile.Write(ref _buttonRegion[0], region);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_thread is not null)
        {
            throw new InvalidOperationException("Mouse watcher already started.");
        }

        using var started = new ManualResetEventSlim(false);
        Exception? failure = null;
        _thread = new Thread(() =>
        {
            try
            {
                started.Set();
                RunLoop();
            }
            catch (Exception exception)
            {
                failure = exception;
                Diagnostics.LogException("mouse poll loop", exception);
                started.Set();
            }
        })
        {
            IsBackground = true,
            Name = "DSH.Selection.MousePoll"
        };
        _thread.Start();
        if (!started.Wait(TimeSpan.FromSeconds(3)))
        {
            throw new TimeoutException("Mouse watcher thread did not start.");
        }
        if (failure is not null)
        {
            throw new InvalidOperationException("Unable to start global mouse watcher.", failure);
        }
        Diagnostics.Log("mouse watcher started (global polling)");
    }

    private void RunLoop()
    {
        LogDesktopContext();
        // Attach a message queue to this sampler thread too. GetAsyncKeyState
        // samples physical buttons, and a thread-local queue keeps the call
        // well-defined on all Windows versions and input stacks.
        NativeMethods.PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
        var wasLeft = false;
        var buttonDown = false;
        var leftDown = false;
        var dragExceeded = false;
        var buttonWasDown = false;
        var rightWasDown = false;
        var middleWasDown = false;
        POINT downPoint = default;
        POINT streakOrigin = default;
        long lastDownTick = 0;
        var currentClickCount = 1;
        var streakCount = 0;
        var lastClickCompleted = false;
        long dragThresholdSq = 64;
        long pollCount = 0;

        while (!_stopping)
        {
            try
            {
                var leftState = NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON);
                var rightState = NativeMethods.GetAsyncKeyState(NativeMethods.VK_RBUTTON);
                var middleState = NativeMethods.GetAsyncKeyState(NativeMethods.VK_MBUTTON);
                var left = (leftState & 0x8000) != 0;
                var right = (rightState & 0x8000) != 0;
                var middle = (middleState & 0x8000) != 0;
                var point = NativeMethods.GetCursorPos(out var cursor) ? cursor : downPoint;
                pollCount++;

                var region = Volatile.Read(ref _buttonRegion[0]);
                if (left && !wasLeft)
                {
                    buttonDown = region is not null && region.Contains(point);
                    if (buttonDown)
                    {
                        buttonWasDown = true;
                        ResetStreak(ref streakCount, ref lastClickCompleted, ref currentClickCount);
                        ResetLeft(ref leftDown, ref dragExceeded);
                    }
                    else
                    {
                        buttonWasDown = false;
                        RaisePointerInterrupted();
                        var now = (long)NativeMethods.GetTickCount64();
                        var doubleClickTime = (long)NativeMethods.GetDoubleClickTime();
                        var clickWidth = Math.Max(4, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXDOUBLECLK));
                        var clickHeight = Math.Max(4, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYDOUBLECLK));
                        var continues = lastClickCompleted
                            && streakCount > 0
                            && now >= lastDownTick
                            && now - lastDownTick <= doubleClickTime
                            && Math.Abs(point.X - streakOrigin.X) <= clickWidth
                            && Math.Abs(point.Y - streakOrigin.Y) <= clickHeight;
                        currentClickCount = continues ? streakCount + 1 : 1;
                        if (!continues) streakOrigin = point;
                        lastDownTick = now;
                        streakCount = 0;
                        lastClickCompleted = false;
                        leftDown = true;
                        downPoint = point;
                        dragExceeded = false;
                        var dragThreshold = Math.Max(
                            6,
                            Math.Max(NativeMethods.GetSystemMetrics(NativeMethods.SM_CXDRAG),
                                NativeMethods.GetSystemMetrics(NativeMethods.SM_CYDRAG)));
                        dragThresholdSq = (long)dragThreshold * dragThreshold;
                        Diagnostics.Log($"pointer left-down at=({point.X},{point.Y}) count={currentClickCount}");
                    }
                }
                else if (!left && wasLeft)
                {
                    if (buttonDown || buttonWasDown)
                    {
                        buttonDown = false;
                        buttonWasDown = false;
                        ResetLeft(ref leftDown, ref dragExceeded);
                        Diagnostics.Log("pointer left-up on translate button");
                    }
                    else if (leftDown)
                    {
                        leftDown = false;
                        var dx = (long)point.X - downPoint.X;
                        var dy = (long)point.Y - downPoint.Y;
                        var dragged = dragExceeded || dx * dx + dy * dy > dragThresholdSq;
                        Diagnostics.Log($"pointer left-up at=({point.X},{point.Y}) distanceSq={dx * dx + dy * dy} dragged={dragged}");
                        if (dragged)
                        {
                            ResetStreak(ref streakCount, ref lastClickCompleted, ref currentClickCount);
                            RaiseGesture(SelectionGestureKind.Drag, point, 1);
                        }
                        else
                        {
                            streakCount = currentClickCount;
                            lastClickCompleted = true;
                            if (streakCount >= 2)
                            {
                                var kind = streakCount >= 3 ? SelectionGestureKind.TripleClick : SelectionGestureKind.DoubleClick;
                                RaiseGesture(kind, point, streakCount);
                            }
                        }
                    }
                }
                else if (left && leftDown && !dragExceeded)
                {
                    var dx = (long)point.X - downPoint.X;
                    var dy = (long)point.Y - downPoint.Y;
                    if (dx * dx + dy * dy > dragThresholdSq) dragExceeded = true;
                }

                if (right && !rightWasDown)
                {
                    ResetStreak(ref streakCount, ref lastClickCompleted, ref currentClickCount);
                    ResetLeft(ref leftDown, ref dragExceeded);
                    RaisePointerInterrupted();
                }
                if (middle && !middleWasDown)
                {
                    ResetStreak(ref streakCount, ref lastClickCompleted, ref currentClickCount);
                    ResetLeft(ref leftDown, ref dragExceeded);
                    RaisePointerInterrupted();
                }
                rightWasDown = right;
                middleWasDown = middle;
                wasLeft = left;
                if (pollCount == 1 || pollCount % 600 == 0)
                {
                    Diagnostics.Log($"mouse watcher heartbeat polls={pollCount} cursor=({point.X},{point.Y}) leftState=0x{leftState:X4} region={(region is null ? "none" : "set")}");
                }
            }
            catch (Exception exception)
            {
                Diagnostics.LogException("mouse poll iteration", exception);
            }
            Thread.Sleep(8);
        }
    }

    private static void LogDesktopContext()
    {
        try
        {
            var station = NativeMethods.GetProcessWindowStation();
            var desktop = NativeMethods.GetThreadDesktop(NativeMethods.GetCurrentThreadId());
            var input = NativeMethods.OpenInputDesktop(0, false, 0x0001);
            Diagnostics.Log($"desktop context: station={ObjectName(station)} desktop={ObjectName(desktop)} inputDesktop={ObjectName(input)} pid={Environment.ProcessId}");
            if (input != IntPtr.Zero) NativeMethods.CloseDesktop(input);
        }
        catch (Exception exception)
        {
            Diagnostics.LogException("desktop context", exception);
        }
    }

    private static string ObjectName(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return "<none>";
        var builder = new StringBuilder(256);
        return NativeMethods.GetUserObjectInformationW(handle, 2, builder, (uint)builder.Capacity * 2, out _)
            ? builder.ToString()
            : $"<error:{System.Runtime.InteropServices.Marshal.GetLastWin32Error()}>";
    }

    private static void ResetStreak(ref int streakCount, ref bool lastClickCompleted, ref int currentClickCount)
    {
        streakCount = 0;
        lastClickCompleted = false;
        currentClickCount = 0;
    }

    private static void ResetLeft(ref bool leftDown, ref bool dragExceeded)
    {
        leftDown = false;
        dragExceeded = false;
    }

    private void RaiseGesture(SelectionGestureKind kind, POINT point, int clickCount)
    {
        var serial = Interlocked.Increment(ref _serial);
        Diagnostics.Log($"gesture candidate kind={kind} point=({point.X},{point.Y})");
        GestureDetected?.Invoke(new SelectionGesture(kind, point, clickCount, serial));
    }

    private void RaisePointerInterrupted()
    {
        var serial = Interlocked.Increment(ref _serial);
        PointerInterrupted?.Invoke(serial);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stopping = true;
        var thread = _thread;
        if (thread is not null && thread.IsAlive) thread.Join(1200);
    }
}
