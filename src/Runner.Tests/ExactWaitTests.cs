using System.Text.Json.Nodes;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>When a wait of "run until exact" starts and ends in one game, and how the runner judges two games.</summary>
public class ExactWaitTests
{
    [Test]
    public void The_first_hit_is_kept_when_the_condition_is_false_again()
    {
        var holds = true;
        var wait = new ExactWait(1, () => holds, ticks: 100, timer: 10, within: 50);
        wait.Check("map 0", 103, 11, 103);
        holds = false;
        wait.Check("step", 106, 12, 106);
        Assert.That((wait.Reason, wait.Clock, wait.Tick, wait.Timer), Is.EqualTo((ExactWait.Reached, "map 0", 103, 11)));
    }

    [Test]
    public void The_condition_still_counts_on_the_last_allowed_tick()
    {
        var reached = new ExactWait(1, () => true, 100, 10, 50);
        reached.Check("map 0", 150, 11, 150);
        var never = new ExactWait(1, () => false, 100, 10, 50);
        never.Check("map 0", 149, 11, 149);
        Assert.That(never.Reason, Is.Null);
        never.Check("map 0", 150, 11, 150);
        Assert.That((reached.Reason, never.Reason), Is.EqualTo((ExactWait.Reached, ExactWait.Late)));
    }

    [Test]
    public void A_map_that_is_gone_ends_the_wait_before_the_condition_is_asked()
    {
        var wait = new ExactWait(1, () => throw new InvalidOperationException("asked"), 100, 10, 50);
        wait.Check("world", 7, 11, null);
        Assert.That((wait.Reason, wait.Error), Is.EqualTo((ExactWait.MapGone, (string?)null)));
    }

    [Test]
    public void A_condition_that_throws_ends_the_wait_with_its_error()
    {
        var wait = new ExactWait(1, () => throw new InvalidOperationException("no such thing"), 100, 10, 50);
        wait.Check("world", 7, 11, 100);
        Assert.That(wait.Reason, Is.EqualTo(ExactWait.Failed));
        Assert.That(wait.Error, Does.Contain("no such thing"));
    }

    [Test]
    public void A_map_that_stands_still_for_600_steps_ends_the_wait()
    {
        var wait = new ExactWait(1, () => false, 100, 10, 50);
        wait.StepDone("step", 400, 101);
        wait.StepDone("step", 400 + ExactWait.StallSteps - 1, 101);
        Assert.That(wait.Reason, Is.Null);
        wait.StepDone("step", 400 + ExactWait.StallSteps, 101);
        Assert.That((wait.Reason, wait.Timer), Is.EqualTo((ExactWait.StoodStill, 1000)));
    }

    [Test]
    public void The_second_player_starts_the_wait_whoever_it_is()
    {
        foreach (var (first, second) in new[] { ("host", "client"), ("client", "host") })
        {
            var readiness = new ExactReadiness();
            Assert.That(readiness.Ready(1, first, "x", out _), Is.False);
            Assert.That(readiness.Ready(1, second, "x", out var conflict), Is.True);
            Assert.That(conflict, Is.Null);
        }
    }

    [Test]
    public void Different_requests_and_a_player_who_asks_twice_are_conflicts()
    {
        var readiness = new ExactReadiness();
        readiness.Ready(1, "host", "x", out _);
        Assert.That(readiness.Ready(1, "client", "y", out var different), Is.True);
        Assert.That(different, Does.Contain("x").And.Contain("y"));
        readiness.Ready(2, "host", "x", out _);
        Assert.That(readiness.Ready(2, "host", "x", out var twice), Is.True);
        Assert.That(twice, Does.Contain("asked twice"));
    }

    [Test]
    public void A_wait_that_only_one_player_asked_for_never_pairs_with_a_later_one()
    {
        var readiness = new ExactReadiness();
        readiness.Ready(1, "host", "x", out _);
        Assert.That(readiness.Ready(2, "client", "x", out _), Is.False);
        // The other player's command for the older wait comes late.
        Assert.That(readiness.Ready(1, "client", "x", out _), Is.False);
        Assert.That(readiness.Ready(2, "host", "x", out var conflict), Is.True);
        Assert.That(conflict, Is.Null);
    }

    [Test]
    public void A_cancelled_wait_does_not_start_and_a_late_cancel_leaves_a_newer_one_alone()
    {
        var readiness = new ExactReadiness();
        readiness.Ready(1, "host", "x", out _);
        readiness.Cancel(1);
        Assert.That(readiness.Ready(1, "client", "x", out _), Is.False);
        readiness.Ready(3, "host", "x", out _);
        readiness.Cancel(2);
        Assert.That(readiness.Ready(3, "client", "x", out _), Is.True);
    }

    private static JsonObject Result(string reason = "reached", int hit = 110, int stop = 21) => new()
    {
        ["id"] = 1, ["error"] = null, ["replayed"] = false,
        ["same"] = new JsonObject
        {
            ["reason"] = reason, ["start"] = new JsonObject { ["ticks"] = 100, ["timer"] = 10 }, ["limit"] = 150L,
            ["hit"] = new JsonObject { ["clock"] = "map 0", ["tick"] = hit, ["timer"] = 20 },
            ["stop"] = new JsonObject { ["timer"] = stop, ["clocks"] = new JsonObject { ["world"] = 90, ["map 0"] = 112 } },
        },
    };

    [Test]
    public void Two_games_that_stopped_alike_are_a_success_and_a_difference_is_named()
    {
        Assert.That(ExactWaits.Problem(Result(), Result()), Is.Null);
        Assert.That(ExactWaits.Problem(Result(), Result(hit: 111)), Does.Contain("hit.tick").And.Contain("110").And.Contain("111"));
    }

    [Test]
    public void A_limit_that_both_games_reach_is_a_failure_that_names_it() =>
        Assert.That(ExactWaits.Problem(Result("late"), Result("late")), Does.Contain("50 ticks"));

    [Test]
    public void Only_a_game_past_the_stop_without_a_result_missed_it()
    {
        JsonObject Report(int timer, JsonObject? result) => new() { ["timer"] = timer, ["result"] = result };
        Assert.That(ExactWaits.Missed(Result(), Report(21, null), desynced: false), Is.False);
        Assert.That(ExactWaits.Missed(Result(), Report(22, null), desynced: false), Is.True);
        // A desynced game may stand still before it gets there.
        Assert.That(ExactWaits.Missed(Result(), Report(21, null), desynced: true), Is.True);
        // It stopped, and only its log line has not been read yet.
        Assert.That(ExactWaits.Missed(Result(), Report(500, Result()), desynced: true), Is.False);
    }

    [Test]
    public void A_clock_that_went_on_after_the_stop_is_named()
    {
        JsonObject Snapshot(int map, int world) => new()
        {
            ["world_ticks"] = world, ["maps"] = new JsonArray(new JsonObject { ["id"] = 0, ["ticks"] = map }),
        };
        Assert.That(ExactWaits.MovedOn(Result(), Snapshot(112, 90)), Is.Null);
        Assert.That(ExactWaits.MovedOn(Result(), Snapshot(113, 90)), Does.Contain("map 0"));
        Assert.That(ExactWaits.MovedOn(Result(), Snapshot(112, 91)), Does.Contain("world"));
    }
}
