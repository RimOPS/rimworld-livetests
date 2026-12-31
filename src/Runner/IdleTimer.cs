using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiveTests.Runner;

/// <summary>
/// The time Windows counts without input before it turns the display off, sleeps, starts the screen saver or locks the
/// session. A script starts a run with nobody at the keyboard, so part of that time may be gone already, and a game
/// draws nothing in a locked session.
/// </summary>
internal static class IdleTimer
{
    /// <summary>
    /// Starts the time again, once; does nothing outside Windows. Changes no setting and never throws: a time that
    /// goes on is a warning, not a failed run.
    /// </summary>
    public static void Reset(TextWriter log)
    {
        if (OperatingSystem.IsWindows()) Reset(log, IsLocked, RequireDisplay, SendEmptyMove);
    }

    /// <param name="log">Gets one line: the reset, or a warning.</param>
    /// <param name="isLocked">Whether the session is locked, where no input arrives.</param>
    /// <param name="resets">What resets the timers. One that fails throws, and the others still run.</param>
    internal static void Reset(TextWriter log, Func<bool> isLocked, params Action[] resets)
    {
        var problems = new List<string>();
        try
        {
            if (isLocked()) problems.Add("the session is locked");
        }
        catch (Exception e)
        {
            problems.Add(e.Message);
        }
        if (problems.Count == 0)
            foreach (var reset in resets)
                try
                {
                    reset();
                }
                catch (Exception e)
                {
                    problems.Add(e.Message);
                }
        log.WriteLine(problems.Count == 0
            ? "Reset the Windows inactivity timer: its timeouts start again now."
            : $"Warning: could not reset the Windows inactivity timer: {string.Join("; ", problems)}. "
                + "Cases that need a drawn window are BLOCKED while the session is locked.");
    }

    private static bool IsLocked()
    {
        if (!WTSQuerySessionInformation(0, CurrentSession, SessionInfoEx, out var info, out _))
            throw Failed("WTSQuerySessionInformation");
        try
        {
            // WTSINFOEX: the level, then from byte 8 the session's ID, its state and its flags. 0 is locked.
            return Marshal.ReadInt32(info, 16) == 0;
        }
        finally
        {
            WTSFreeMemory(info);
        }
    }

    // Without ES_CONTINUOUS the call resets the timers once and holds nothing.
    private static void RequireDisplay()
    {
        if (SetThreadExecutionState(SystemRequired | DisplayRequired) == 0)
            throw new InvalidOperationException("SetThreadExecutionState failed");
    }

    // The call above is not input: Microsoft does not promise that it holds off the screen saver, and the time since the
    // last input, which the lock policy counts, goes on. A mouse move by zero pixels is input, but moves no pointer.
    private static void SendEmptyMove()
    {
        var move = new Input { Type = InputMouse, Mouse = new MouseInput { Flags = MouseMove } };
        if (SendInput(1, in move, Marshal.SizeOf<Input>()) != 1) throw Failed("SendInput");
        // Windows does not tell when it drops the input, such as while a program run as administrator is in front.
        var watch = Stopwatch.StartNew();
        while (SinceLastInput() > watch.Elapsed + ClockStep)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(1))
                throw new InvalidOperationException("Windows did not count the mouse move, maybe because a program run as administrator is in front");
            Thread.Sleep(10);
        }
    }

    private static TimeSpan SinceLastInput()
    {
        var last = new LastInput { Size = Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref last)) throw new InvalidOperationException("GetLastInputInfo failed");
        // Both count milliseconds since the start of Windows and wrap around.
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - last.Time));
    }

    private static InvalidOperationException Failed(string call) =>
        new($"{call} failed: {new Win32Exception(Marshal.GetLastPInvokeError()).Message.TrimEnd('.')}");

    /// <summary>More than one step of the clock that Windows stamps input with, about 16 ms.</summary>
    private static readonly TimeSpan ClockStep = TimeSpan.FromMilliseconds(50);

    private const int CurrentSession = -1, SessionInfoEx = 25;
    private const uint SystemRequired = 1, DisplayRequired = 2, InputMouse = 0, MouseMove = 1;

    // INPUT is a union; the mouse event is its largest member.
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public int Size;
        public uint Time;
    }

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(nint server, int session, int infoClass, out nint buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint memory);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, in Input inputs, int size);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);
}
