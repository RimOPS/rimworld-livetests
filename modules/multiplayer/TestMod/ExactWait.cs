#nullable enable
using System;

namespace LiveTests;

// Without a type of RimWorld or Multiplayer, so the runner's tests compile this file too and test it outside the game.

/// <summary>
/// One wait of "run until exact" in one game: whether it is over, and why. Everything here follows from the ticks and from
/// the steps of Multiplayer's timer, so both games, and one that replays the commands, come to the same end.
/// </summary>
internal sealed class ExactWait
{
    public const string Reached = "reached", Late = "late", MapGone = "map gone", StoodStill = "stood still", Failed = "error",
        Reloaded = "reloaded";

    /// <summary>
    /// After how many steps without a tick of the wait's map it is given up. The timer goes on while a map is paused, about
    /// 60 steps per second.
    /// </summary>
    public const int StallSteps = 600;

    private readonly Func<bool>? condition;
    private int lastTicks, lastProgress;

    /// <param name="ticks">The ticks of the wait's map when it starts.</param>
    /// <param name="within">After how many of its ticks the wait is given up.</param>
    public ExactWait(int id, Func<bool>? condition, int ticks, int timer, int within)
    {
        Id = id;
        this.condition = condition;
        StartTicks = lastTicks = ticks;
        StartTimer = lastProgress = timer;
        Limit = (long)ticks + within;
    }

    public int Id { get; }
    public int StartTicks { get; }
    public int StartTimer { get; }
    public long Limit { get; }

    /// <summary>Why the wait is over: the first reason counts. Null while it goes on.</summary>
    public string? Reason { get; private set; }

    /// <summary>The clock whose tick ended the wait, such as "map 0" or "world", its tick, and the timer's step.</summary>
    public string? Clock { get; private set; }
    public int Tick { get; private set; }
    public int Timer { get; private set; }

    /// <summary>What went wrong, for <see cref="Failed"/>.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// Looks at the condition after a tick of <paramref name="clock"/>. <paramref name="ticks"/> are those of the wait's map,
    /// null when it is gone. On the last allowed tick the condition still counts.
    /// </summary>
    public void Check(string clock, int tick, int timer, int? ticks)
    {
        if (Reason != null) return;
        try
        {
            var reason = ticks == null ? MapGone : condition!() ? Reached : ticks >= Limit ? Late : null;
            if (reason != null) End(reason, clock, tick, timer);
        }
        catch (Exception e)
        {
            Fail(e.ToString(), clock, tick, timer);
        }
    }

    /// <summary>
    /// Ends a wait whose map no longer ticks. Called once at the end of each step, with the timer after it.
    /// </summary>
    public void StepDone(string clock, int timer, int? ticks)
    {
        if (Reason != null || ticks == null) return;
        if (ticks != lastTicks) (lastTicks, lastProgress) = (ticks.Value, timer);
        else if (timer - lastProgress >= StallSteps) End(StoodStill, clock, ticks.Value, timer);
    }

    public void Fail(string error, string clock, int tick, int timer)
    {
        if (Reason != null) return;
        Error = error;
        End(Failed, clock, tick, timer);
    }

    public void End(string reason, string clock, int tick, int timer)
    {
        if (Reason == null) (Reason, Clock, Tick, Timer) = (reason, clock, tick, timer);
    }
}

/// <summary>
/// Which wait is asked for. Each player's game sends the same "ready", and the wait starts with the second one, so that what
/// either player ordered before comes first. Cleared for a game that was loaded, as that one replays its commands.
/// </summary>
internal sealed class ExactReadiness
{
    private int id = -1, over = -1;
    private string? role, text;

    /// <summary>
    /// Takes one ready. True when it is the second one and the wait starts. A newer wait replaces one that only one player
    /// asked for. An older one, or one that was cancelled or has started, is left alone.
    /// </summary>
    /// <param name="conflict">Why the wait can't start, when the two games asked for different things.</param>
    public bool Ready(int newId, string newRole, string newText, out string? conflict)
    {
        conflict = null;
        if (newId <= over || newId < id) return false;
        if (newId > id)
        {
            (id, role, text) = (newId, newRole, newText);
            return false;
        }

        if (newRole == role) conflict = $"The {newRole} asked twice for wait {newId}";
        else if (newText != text) conflict = $"The games asked for different waits: the {role} for {text}, the {newRole} for {newText}";
        over = newId;
        return true;
    }

    /// <summary>Forgets a wait, and one that only half started. A cancel that comes late leaves a newer one alone.</summary>
    public void Cancel(int cancelled) => over = Math.Max(over, cancelled);
}
