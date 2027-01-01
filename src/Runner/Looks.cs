namespace LiveTests.Runner;

/// <summary>
/// The pauses of one wait that asks a game again and again. Most waits are over soon, so after its first look, which comes at
/// once, a wait looks again after 100 ms, then after 200 ms, and then every 500 ms. The wait keeps its own time limit.
/// Use it only where the condition is a lasting result of the action before it: an early look also sees what holds only for
/// a moment. It is not for work that is repeated, tries that are counted, or time that a game needs to draw.
/// </summary>
internal sealed class Looks
{
    private int pauses;

    internal static TimeSpan Pause(int before) => TimeSpan.FromMilliseconds(before switch { 0 => 100, 1 => 200, _ => 500 });

    /// <summary>Waits until it is time for the next look.</summary>
    public Task NextAsync(CancellationToken ct) => Task.Delay(Pause(pauses++), ct);
}
