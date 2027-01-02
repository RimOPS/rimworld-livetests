using System.Diagnostics;
using System.Text.Json.Nodes;

namespace LiveTests.Runner;

internal static partial class Suites
{
    static partial void RegisterCasePack(List<SuiteDefinition> suites) => suites.AddRange([.. ExactPauseSuite.Definitions, UnknownOptionSuite.Definition]);
}

/// <summary>
/// <c>RunUntilExactAsync</c> in real games: both stop themselves at the right tick, at every speed, with one map and with
/// two, and a wait that goes wrong fails soon and says why. Once with async time and once without.
/// </summary>
internal sealed class ExactPauseSuite(Peer hostPeer, Peer clientPeer, CancellationToken token, bool asyncTime)
    : MultiplayerSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition[] Definitions =
    [
        Define("exact-pause", "Both games stop themselves, with async time", [], (h, c, t) => new ExactPauseSuite(h, c, t, true)),
        Define("exact-pause-one-speed", "Both games stop themselves, without async time", [], (h, c, t) => new ExactPauseSuite(h, c, t, false)),
    ];

    private const string SecondMap = "second";

    /// <summary>How long a wait that fails may take, far more than it needs and far less than its limit of 180 s.</summary>
    private const int FailSeconds = 30;

    // The fewest and the most ticks a map has in one step. Superfast has 12 on a map where nothing happens. The first
    // step can differ: one tick more on a clock that has never run, and as little as one tick after a slower speed, whose last
    // tick it still has to pay for. So 100 ticks are about 100 steps at Normal, 9 to 18 at Superfast and 7 or 8 at Ultrafast.
    private static readonly Dictionary<string, (int Fewest, int Most)> Steps = new()
    {
        ["Normal"] = (1, 1), ["Superfast"] = (6, 12), ["Ultrafast"] = (15, 15),
    };

    public override List<CaseResult> Cases { get; } =
    [
        new("EX01", "Host and join"),
        new("EX02", "One map: both games stop at the tick asked for, at every speed"),
        new("EX03", "A client that joins again from an older snapshot stops where the games did"),
        new("EX04", "Two maps: both games stop at the tick asked for, at every speed, by the clock of either map"),
        new("EX05", "An order given right before the wait by either player comes first"),
        new("EX06", "A wait that no game reaches fails after its limit, and the next one works"),
        new("EX07", "A condition that throws fails the wait with its error, and the next one works"),
        new("EX08", "The ordinary pause and resume still work after exact waits"),
        new("EX09", "A wait that only one game reaches fails within seconds with both games' state"),
        new("EX10", "Games that stop at different ticks fail the wait, and the report has every stop"),
    ];

    public override async Task RunAsync()
    {
        await Step("EX01", async () =>
        {
            var joined = await Connect(ConfigSync.Off, asyncTime: asyncTime);
            await host.InvokeAsync("pause", ct);
            await WaitPair(p => p.All(MultiplayerAcceptance.Paused), PauseGraceSeconds);
            return joined;
        });
        await Step("EX02", () => TicksAsync(null));
        await Step("EX03", ReplayAsync);
        await Step("EX04", async () =>
        {
            await host.RequestAsync("new map", "map_created", new JsonObject { ["name"] = SecondMap, ["size"] = 75 }, ct, timeoutSeconds: 120);
            await WaitPair(p => p.All(s => s["maps"]!.AsArray().Count == 2 && MultiplayerAcceptance.Paused(s)));
            return new JsonObject { ["first"] = await TicksAsync(null), ["second"] = await TicksAsync(SecondMap) };
        });
        await Step("EX05", OrdersFirstAsync);
        await Step("EX06", () => FailsAsync("never", new JsonObject { ["within"] = 200 }, "200 ticks", "late"));
        await Step("EX07", async () => new JsonObject
        {
            ["while it runs"] = await FailsAsync("broken", new JsonObject { ["count"] = 100 }, "breaks on purpose", "error"),
            ["at the start"] = await FailsAsync("broken at the start", null, "never starts", "error"),
        });
        await Step("EX08", OrdinaryAsync);
        // Last: the two games are apart after each of them.
        await Step("EX09", OneGameAsync);
        await Step("EX10", DifferentTicksAsync);
    }

    // The ticks a wait must stop at are known, so two games that are wrong alike don't pass.
    private async Task<JsonNode> TicksAsync(string? map)
    {
        var evidence = new JsonObject();
        foreach (var speed in Steps.Keys) evidence[speed] = await WaitTicksAsync(100, speed, map);
        return evidence;
    }

    private async Task<JsonObject> WaitTicksAsync(int count, string speed, string? map = null)
    {
        var (fewest, most) = Steps[speed];
        var stopped = await RunUntilExactAsync("ticks", new JsonObject { ["count"] = count, ["map"] = map }, speed);
        var clock = "map " + stopped["map"];
        var (start, hit, late) = ((int)stopped["start"]!["ticks"]!, stopped["hit"]!, (int)stopped["late"]!);
        if ((string?)hit["clock"] != clock || (int)hit["tick"]! != start + count)
            throw new CaseFailure($"{count} ticks after {start} on {clock} is not {hit.ToJsonString()}", stopped);
        // The step is over when the timer moves on, and the games stop then.
        if ((int)stopped["stop"]!["timer"]! != (int)hit["timer"]! + 1 || late < 0 || late > most
            || (int)stopped["stop"]!["clocks"]![clock]! != start + count + late)
            throw new CaseFailure($"The games did not stop at the end of the step at {speed}", stopped);
        // How many steps it took shows that the games really ran at this speed.
        var steps = (int)hit["timer"]! - (int)stopped["start"]!["timer"]! + 1;
        if (steps < (count - 1 + most - 1) / most || steps > (count + fewest - 1) / fewest + 1)
            throw new CaseFailure($"{count} ticks took {steps} steps, which is not {speed}", stopped);
        return stopped;
    }

    // The client's last join point is older than every wait of EX02 and the run after them, so it replays them all.
    private async Task<JsonNode> ReplayAsync()
    {
        var live = await WaitTicksAsync(100, "Ultrafast");
        var after = await WaitTicksAsync(50, "Normal");
        var before = await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
        await client.EventAsync("rejoin", "rejoin_requested", ct);
        var pair = await WaitPair(p => (bool?)p[1]["rejoin_reconstructed"] == true && p.All(MultiplayerAcceptance.Paused), 180);
        // IDs count up from 1 through the suite.
        var replayed = new JsonArray();
        for (var id = 1; id <= Steps.Count + 2; id++)
        {
            var reports = await Both(p => p.RequestAsync("exact report", "exact_report", new JsonObject { ["id"] = id }, ct));
            var (onHost, onClient) = (reports[0]["result"]!, reports[1]["result"]!);
            if ((bool)onHost["replayed"]! || !(bool)onClient["replayed"]!)
                throw new CaseFailure($"Wait {id} was not replayed by the client alone", new JsonObject { ["host"] = onHost.DeepClone(), ["client"] = onClient.DeepClone() });
            var differences = Acceptance.Differences(onHost["same"], onClient["same"], "live", "replayed");
            if (differences.Count > 0) throw new CaseFailure($"The replayed wait {id} did not stop where the games did: " + string.Join("; ", differences));
            replayed.Add(onClient.DeepClone());
        }
        // A replay that ran on after a stop would show here, whatever it noted.
        for (var i = 0; i < 2; i++)
            if ((int)pair[i]["world_ticks"]! != (int)before[i]["world_ticks"]! || (int)pair[i]["maps"]![0]!["ticks"]! != (int)before[i]["maps"]![0]!["ticks"]!)
                throw new CaseFailure("The games are at other ticks after the client joined again", new JsonObject { ["before"] = Arr(before), ["after"] = Arr(pair) });
        return new JsonObject { ["live"] = live, ["after"] = after, ["replayed"] = replayed };
    }

    // The order is only sent, not waited for: a wait that overtakes it runs on to its limit instead of holding at the start.
    private async Task<JsonNode> OrdersFirstAsync()
    {
        var evidence = new JsonObject();
        foreach (var peer in new[] { host, client, host, client })
        {
            var count = (int)(await WaitPair(p => (int)p[0]["orders"]! == (int)p[1]["orders"]!))[0]["orders"]! + 1;
            await peer.InvokeAsync("order", ct);
            var stopped = await RunUntilExactAsync("orders", new JsonObject { ["count"] = count, ["within"] = 100 }, "Ultrafast");
            if ((bool?)stopped["at_start"] != true) throw new CaseFailure($"The wait started before the {peer.Role}'s order", stopped);
            evidence[$"{peer.Role} {count}"] = stopped;
        }
        return evidence;
    }

    // Passes only when the wait fails for the right reason, soon, and with what both games noted.
    private async Task<JsonNode> FailsAsync(string until, JsonObject? with, string says, string reason)
    {
        var (failure, seconds) = await FailureAsync(until, with);
        if (!failure.Message.Contains(says) || (string?)failure.Evidence?["host_stop"]?["same"]?["reason"] != reason
            || (string?)failure.Evidence?["client_stop"]?["same"]?["reason"] != reason)
            throw new CaseFailure($"The wait failed for another reason than \"{reason}\": {failure.Message}", failure.Evidence);
        return new JsonObject { ["seconds"] = seconds, ["failure"] = failure.Message, ["next"] = await WaitTicksAsync(100, "Superfast") };
    }

    private async Task<(CaseFailure Failure, double Seconds)> FailureAsync(string until, JsonObject? with)
    {
        var time = Stopwatch.StartNew();
        try
        {
            await RunUntilExactAsync(until, with, "Ultrafast");
        }
        catch (CaseFailure e)
        {
            var seconds = Math.Round(time.Elapsed.TotalSeconds, 1);
            return seconds <= FailSeconds ? (e, seconds) : throw new CaseFailure($"The wait took {seconds} s to fail: {e.Message}", e.Evidence);
        }
        throw new CaseFailure($"The wait for \"{until}\" passed");
    }

    private async Task<JsonNode> OrdinaryAsync()
    {
        var before = await WaitPair();
        var ran = await RunPairUntil(p => p.Select((s, i) => (int)s["world_ticks"]! >= (int)before[i]["world_ticks"]! + 60).All(r => r));
        var paused = await WaitPair(p => p.All(MultiplayerAcceptance.Paused) && (int)p[0]["world_ticks"]! == (int)p[1]["world_ticks"]!);
        return new JsonObject { ["ran"] = Arr(ran), ["paused"] = Arr(paused) };
    }

    // The client's stop can come before the runner notices the host's, after it, or, when the cancel is faster, never. The report
    // has to say what the games themselves know, whichever it is.
    private async Task<JsonNode> DifferentTicksAsync()
    {
        var (failure, seconds) = await FailureAsync("ticks, later on one game", new JsonObject { ["count"] = 100, ["later"] = 100, ["role"] = "client" });
        if (!failure.Message.Contains("Only the host stopped at first") && !failure.Message.Contains("did not stop alike"))
            throw new CaseFailure("The wait failed for another reason than two different stops: " + failure.Message, failure.Evidence);
        var stop = (int)failure.Evidence!["wait"]!["id"]!;
        foreach (var peer in new[] { host, client })
        {
            var known = (await peer.RequestAsync("exact report", "exact_report", new JsonObject { ["id"] = stop }, ct))["result"];
            if (!JsonNode.DeepEquals(known, failure.Evidence![peer.Role + "_stop"]))
                throw new CaseFailure($"The report does not have the {peer.Role}'s stop: {known?.ToJsonString() ?? "none"}", failure.Evidence);
        }
        // Only the first of the three shows that a stop after the failure still gets into the report.
        var way = failure.Evidence!["client_stop"] == null ? "cancelled first"
            : failure.Message.Contains("Only the host stopped at first") ? "late stop" : "both seen at once";
        await ResyncClientAsync();
        return new JsonObject
        {
            ["way"] = way, ["seconds"] = seconds, ["failure"] = failure.Message, ["next"] = await WaitTicksAsync(100, "Superfast"),
        };
    }

    private async Task<JsonNode> OneGameAsync()
    {
        var (failure, seconds) = await FailureAsync("ticks on one game", new JsonObject { ["count"] = 100, ["role"] = "host" });
        if (!failure.Message.Contains("Only the host stopped") || (string?)failure.Evidence?["host_stop"]?["same"]?["reason"] != "reached"
            || failure.Evidence?["client_stop"] != null)
            throw new CaseFailure("The wait failed for another reason than the client's missing stop: " + failure.Message, failure.Evidence);
        await ResyncClientAsync();
        return new JsonObject { ["seconds"] = seconds, ["failure"] = failure.Message, ["next"] = await WaitTicksAsync(100, "Superfast") };
    }
}
