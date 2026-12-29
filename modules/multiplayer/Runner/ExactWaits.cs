using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// Waits after which both games stop themselves, at the end of the step in which a condition first holds.
internal abstract partial class MultiplayerSuite
{
    /// <summary>How long ending a failed wait may take.</summary>
    private const int ExactCleanupSeconds = 10;

    // Counts up through a suite, so that a command that comes late can't be taken for one of a later wait.
    private int exactWaits;

    /// <summary>
    /// Runs the paused game at <paramref name="speed"/> until <paramref name="until"/> holds, and both games stop themselves
    /// at the end of that step: at the same tick, and at most one step late. <paramref name="until"/> is one of the test
    /// mod's <c>ExactConditions</c>, and <paramref name="with"/> holds its arguments, such as <c>count</c> for "ticks". It
    /// can also hold <c>within</c>, after how many ticks the wait fails (without it 10,000, and for "ticks" 1,000 more than its
    /// <c>count</c>), and <c>map</c>, the name of the map whose ticks count (the first without it). What either player ordered
    /// before comes first. A setting that Multiplayer sends a moment after its last change may not: wait for its effect before.
    /// <para>
    /// Fails when the condition does not come in time, and when the two games did not do the same, with what both noted.
    /// After a stop of only one game the two are apart for good, as after a desync: see <see cref="ResyncClientAsync"/>.
    /// Returns what both games noted: <c>reason</c>, <c>start</c>, <c>hit</c>, <c>late</c>, <c>at_start</c> when it held
    /// already and no time went by, and <c>stop</c> with every clock.
    /// </para>
    /// <para>
    /// The ordinary pause (<see cref="RunPairUntil"/>, "pause") goes through the server, as a player's does. Cases about
    /// pausing, joining, async time and time votes keep it, and so does a suite with an arbiter.
    /// </para>
    /// </summary>
    protected async Task<JsonObject> RunUntilExactAsync(string until, JsonObject? with = null, string speed = "Normal", int timeoutSeconds = 180)
    {
        if (Arbiter != null)
            throw new CaseFailure("RunUntilExactAsync does not compare the arbiter's stop yet: use the ordinary pause in a suite with an arbiter");
        var request = (JsonObject)(with ?? []).DeepClone();
        if (ExactWaits.Reserved.Where(request.ContainsKey).ToList() is { Count: > 0 } reserved)
            throw new CaseFailure($"\"{string.Join("\", \"", reserved)}\" can't be an argument of a condition, as every wait has its own: {request.ToJsonString()}");
        var id = ++exactWaits;
        (request["id"], request["until"], request["speed"]) = (id, until, speed);
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        await WaitPair(p => p.All(MultiplayerAcceptance.Paused), Math.Min(PauseGraceSeconds, timeoutSeconds));
        Peer[] peers = [host, client];
        var results = new JsonObject?[2];
        var tails = peers.Select(p => new LogTail(p.LogPath)).ToArray();
        try
        {
            await Task.WhenAll(peers.Select(p => p.RequestAsync("run until exact", "exact_sent", request, ct)));
            await ExactStopsAsync(id, request, peers, tails, results, deadline);
            if (ExactWaits.Problem(results[0]!, results[1]!) is { } problem) throw new CaseFailure($"{problem}: {request.ToJsonString()}");
            var paused = await WaitPair(p => p.All(MultiplayerAcceptance.Paused), PauseGraceSeconds);
            for (var i = 0; i < 2; i++)
                if (ExactWaits.MovedOn(results[i]!, paused[i]) is { } moved)
                    throw new CaseFailure($"The {peers[i].Role}'s game went on after its stop: {moved}");
            return (JsonObject)results[0]!["same"]!.DeepClone();
        }
        catch (Exception e) when (e is CaseFailure or TimeoutException or InvalidOperationException)
        {
            var evidence = e is CaseFailure { Evidence: JsonObject own } ? (JsonObject)own.DeepClone() : new JsonObject();
            evidence["wait"] = request.DeepClone();
            evidence["cleanup"] = await EndExactAsync(id, peers, tails, results);
            for (var i = 0; i < 2; i++) evidence[peers[i].Role + "_stop"] = results[i]?.DeepClone();
            throw new CaseFailure($"{e.Message}. Host: {ExactWaits.Show(results[0])}. Client: {ExactWaits.Show(results[1])}", evidence);
        }
    }

    // Reads each game's stop from its log, and looks once a second whether the games desynced.
    private async Task ExactStopsAsync(int id, JsonObject request, Peer[] peers, LogTail[] tails, JsonObject?[] results, DateTime deadline)
    {
        var looked = DateTime.UtcNow;
        while (true)
        {
            JsonObject[]? pair = null;
            if (DateTime.UtcNow - looked > TimeSpan.FromSeconds(1))
            {
                pair = [await host.SnapshotAsync(ct), await client.SnapshotAsync(ct)];
                looked = DateTime.UtcNow;
            }
            // After the snapshots: a game that missed the other's stop often desyncs right away, and that only one stopped says
            // more about the case than the desync that follows from it.
            for (var i = 0; i < 2; i++) results[i] ??= peers[i].NewEvent(tails[i], "exact_stopped", e => (int?)e["id"] == id);
            if (results.All(r => r != null)) return;
            var desynced = pair?.Any(p => (bool?)p["desynced"] == true) == true;
            if (Array.FindIndex(results, r => r != null) is var one and >= 0)
            {
                var other = await peers[1 - one].RequestAsync("exact report", "exact_report", new JsonObject { ["id"] = id }, ct);
                if (ExactWaits.Missed(results[one]!, other))
                    throw new CaseFailure($"Only the {peers[one].Role} stopped at first, and the {peers[1 - one].Role} went on to "
                        + $"{other["clocks"]!.ToJsonString()}{(desynced ? ", and the games have desynced" : "")}: {request.ToJsonString()}");
            }
            if (desynced) throw await DesyncFailureAsync(pair!);
            if (pair != null && DateTime.UtcNow >= deadline)
                throw new CaseFailure("The games neither reached this nor gave up in time: " + request.ToJsonString(),
                    new JsonObject { ["peers"] = Arr(pair) });
            await Task.Delay(50, ct);
        }
    }

    // Leaves no wait behind and the games paused. What fails here is only noted, as the wait's own failure says more. The other
    // game can still stop until the cancel has reached it, so its log is read once more after that.
    private async Task<JsonNode> EndExactAsync(int id, Peer[] peers, LogTail[] tails, JsonObject?[] results)
    {
        var asked = new JsonObject { ["id"] = id };
        var notes = new JsonArray();
        await TryAsync(() => client.RequestAsync("cancel exact", "exact_cancelled", asked, ct, ExactCleanupSeconds));
        await TryAsync(() => host.InvokeAsync("pause", ct));
        var reports = new JsonObject?[2];
        var deadline = DateTime.UtcNow.AddSeconds(ExactCleanupSeconds);
        for (var i = 0; i < 2; i++)
        {
            var peer = i;
            await TryAsync(async () =>
            {
                while (true)
                {
                    reports[peer] = await peers[peer].RequestAsync("exact report", "exact_report", asked, ct, ExactCleanupSeconds);
                    if ((int)reports[peer]!["cancelled"]! == id) return;
                    if (DateTime.UtcNow >= deadline) throw new CaseFailure($"The {peers[peer].Role} did not carry out the cancel in {ExactCleanupSeconds} s");
                    await Task.Delay(50, ct);
                }
            });

            // The answer can overtake the log's line of the same stop.
            var known = reports[i]?["result"] as JsonObject;
            var logLimit = DateTime.UtcNow.AddSeconds(2);
            while ((results[i] ??= peers[i].NewEvent(tails[i], "exact_stopped", e => (int?)e["id"] == id)) == null
                && known != null && DateTime.UtcNow < logLimit)
                await Task.Delay(50, ct);
            results[i] ??= known;
        }
        await TryAsync(async () => notes.Add((JsonNode)Arr(await WaitPair(p => p.All(MultiplayerAcceptance.Paused), ExactCleanupSeconds))));
        return notes;

        async Task TryAsync(Func<Task> step)
        {
            try
            {
                await step();
            }
            catch (Exception e) when (e is CaseFailure or TimeoutException or InvalidOperationException)
            {
                notes.Add((JsonNode)("After the failed wait: " + e.Message));
            }
        }
    }
}

/// <summary>Judges what the two games noted about a wait of <c>RunUntilExactAsync</c>.</summary>
internal static class ExactWaits
{
    /// <summary>What the runner puts into every request itself.</summary>
    public static readonly string[] Reserved = ["id", "until", "speed"];

    /// <summary>Why a pair of results is no success; null when both games reached the condition and stopped alike.</summary>
    public static string? Problem(JsonObject host, JsonObject client)
    {
        var differences = Acceptance.Differences((JsonObject)host["same"]!, (JsonObject)client["same"]!, "host", "client");
        if (differences.Count > 0) return "The games did not stop alike (" + string.Join("; ", differences.Take(10)) + ")";
        return (string?)host["same"]!["reason"] switch
        {
            "reached" => null,
            "late" => $"This did not happen in {(long)host["same"]!["limit"]! - (int)host["same"]!["start"]!["ticks"]!} ticks",
            "map gone" => "The map whose ticks count was gone before this happened",
            "stood still" => "The map whose ticks count stood still in this wait",
            "reloaded" => "The game was loaded again during this wait, and the new one doesn't know it",
            "error" => "Waiting failed with " + ((string?)host["error"])?.Split('\n')[0].Trim(),
            var other => $"The wait ended with an unknown reason, {other}",
        };
    }

    /// <summary>
    /// Whether a game did not see the stop of the other: its report has no result, and its timer, read in the same moment, is
    /// past that stop. A desynced game goes on too, and a desync that comes from the missed stop is only found after it.
    /// </summary>
    public static bool Missed(JsonObject stopped, JsonObject otherReport) =>
        otherReport["result"] == null && (int)otherReport["timer"]! > (int)stopped["same"]!["stop"]!["timer"]!;

    /// <summary>Which map's ticks in a later snapshot are not those of the stop; null when all are.</summary>
    public static string? MovedOn(JsonObject result, JsonObject snapshot)
    {
        var clocks = (JsonObject)result["same"]!["stop"]!["clocks"]!;
        foreach (var map in snapshot["maps"]!.AsArray())
            if ((int?)clocks[$"map {map!["id"]}"] != (int?)map["ticks"])
                return $"map {map["id"]} stopped at {clocks[$"map {map["id"]}"]?.ToJsonString() ?? "no tick"} and is at {map["ticks"]}";
        return (int?)clocks["world"] != (int?)snapshot["world_ticks"]
            ? $"the world stopped at {clocks["world"]} and is at {snapshot["world_ticks"]}" : null;
    }

    public static string Show(JsonObject? result) => result == null ? "no stop" : result["same"]!.ToJsonString();
}
