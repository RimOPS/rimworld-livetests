using System.Diagnostics;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>The reset of the Windows inactivity timer at the start of a run.</summary>
public class IdleTimerTests
{
    private readonly StringWriter log = new();

    [SetUp]
    public void ClearLog() => log.GetStringBuilder().Clear();

    private string[] Lines => log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    [Test]
    public void AResetIsOneLine()
    {
        var calls = new List<string>();
        IdleTimer.Reset(log, () => false, () => calls.Add("display"), () => calls.Add("input"));
        Assert.That(calls, Is.EqualTo(new[] { "display", "input" }));
        Assert.That(Lines, Has.Length.EqualTo(1));
        Assert.That(Lines[0], Does.StartWith("Reset the Windows inactivity timer"));
    }

    [Test]
    public void ALockedSessionIsAWarningAndGetsNoInput()
    {
        IdleTimer.Reset(log, () => true, () => Assert.Fail("Nothing is reset in a locked session."));
        Assert.That(Lines, Has.Length.EqualTo(1));
        Assert.That(Lines[0], Does.StartWith("Warning: could not reset").And.Contain("the session is locked"));
    }

    [Test]
    public void AResetThatFailsIsAWarningAndTheOthersStillRun()
    {
        var sent = false;
        IdleTimer.Reset(log, () => false, () => throw new InvalidOperationException("first failed"), () => sent = true);
        Assert.That(sent, Is.True);
        Assert.That(Lines, Has.Length.EqualTo(1));
        Assert.That(Lines[0], Does.StartWith("Warning: could not reset").And.Contain("first failed"));
    }

    [Test]
    public void ASessionThatCannotBeReadIsAWarning()
    {
        IdleTimer.Reset(log, () => throw new InvalidOperationException("no session"));
        Assert.That(Lines, Has.Length.EqualTo(1));
        Assert.That(Lines[0], Does.StartWith("Warning: could not reset").And.Contain("no session"));
    }

    [Test]
    public void OtherSystemsPrintNothing()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("Windows resets its timer.");
        IdleTimer.Reset(log);
        Assert.That(log.ToString(), Is.Empty);
    }

    // The real calls. A CI job may have no session to reset, so either line is right there, but never an exception.
    [Test]
    public void WindowsAnswersWithOneLineAndThePointerStays()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("Only Windows has the timer.");
        // Somebody may be moving the mouse, so one still pointer out of a few tries is enough.
        var still = false;
        for (var i = 0; i < 20 && !still; i++)
        {
            log.GetStringBuilder().Clear();
            var known = GetCursorPos(out var before);
            IdleTimer.Reset(log);
            Assert.That(Lines, Has.Length.EqualTo(1));
            Assert.That(Lines[0], Does.StartWith("Reset the Windows").Or.StartWith("Warning: could not reset"));
            still = !known || (GetCursorPos(out var after) && after == before);
        }
        Assert.That(still, Is.True);
    }

    [TestCase("--help")]
    [TestCase("cleanup")]
    [TestCase("fetch", "no.such.mod")]
    [TestCase("bundle", "--out", "none.zip", "--test-mod", "none")]
    public async Task OtherCommandsDoNotReset(params string[] args) =>
        Assert.That(await OutputOf(args), Is.Not.Empty.And.Not.Contain("inactivity timer"));

    // The run ends at once: the folder it is given holds no game.
    [Test]
    public async Task ARunResetsOnWindowsOnly()
    {
        var output = await OutputOf([]);
        Assert.That(output, Does.Contain("Setup error"));
        Assert.That(output.Split("inactivity timer"), Has.Length.EqualTo(OperatingSystem.IsWindows() ? 2 : 1));
    }

    /// <summary>What the runner prints, started as a script starts it, with an empty folder as the game.</summary>
    private static async Task<string> OutputOf(string[] args)
    {
        var work = Directory.CreateTempSubdirectory("livetest-").FullName;
        try
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { typeof(Program).Assembly.Location }.Concat(args).Concat(["--work-dir", work, "--game", work]))
                start.ArgumentList.Add(arg);
            start.Environment.Remove(Options.PortVariable);
            using var runner = Process.Start(start)!;
            var (output, errors) = (runner.StandardOutput.ReadToEndAsync(), runner.StandardError.ReadToEndAsync());
            await runner.WaitForExitAsync();
            return await output + await errors;
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct Point(int X, int Y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);
}
