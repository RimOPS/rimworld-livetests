using System.Globalization;

namespace LiveTests.Runner;

/// <summary>
/// Proof of concept for two runs at once on one computer (see poc/README.md): what a run must not share with the other,
/// given in environment variables. Without them everything is as before.
/// </summary>
internal static class Poc
{
    /// <summary>The port a suite's host listens on. The test mod reads the same variable.</summary>
    public const string HostPortVariable = "LIVETEST_HOST_PORT";

    /// <summary>The top of the games' windows, so that a second run's windows do not cover the first one's.</summary>
    public const string WindowTopVariable = "LIVETEST_WINDOW_TOP";

    /// <summary>The folder of the player's own game in Steam's library, when --game is a copy of it elsewhere.</summary>
    public const string OriginalGameVariable = "LIVETEST_ORIGINAL_GAME";

    /// <summary>1: do not save and restore the player's own logs, which two runs would do across each other.</summary>
    public const string LeavePlayerLogsVariable = "LIVETEST_LEAVE_PLAYER_LOGS";

    public static int HostPort => Number(HostPortVariable, Environment.GetEnvironmentVariable(HostPortVariable), 30512, 1, 65535);

    public static int WindowTop => Number(WindowTopVariable, Environment.GetEnvironmentVariable(WindowTopVariable), 50, 0, 10000);

    public static string? OriginalGame => Environment.GetEnvironmentVariable(OriginalGameVariable) is { Length: > 0 } folder ? folder : null;

    public static bool LeavePlayerLogs => Environment.GetEnvironmentVariable(LeavePlayerLogsVariable) == "1";

    internal static int Number(string name, string? value, int otherwise, int min, int max)
    {
        if (string.IsNullOrEmpty(value)) return otherwise;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max
            ? number
            : throw new SetupException($"{name} must be a number from {min} to {max}, not '{value}'.");
    }
}
