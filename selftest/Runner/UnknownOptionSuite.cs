using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// A request with an option that the action doesn't know fails before the action runs, and names it: for a plain action, for
/// a wait, and for a case pack's own action. One that the action knows but doesn't need passes.
/// </summary>
internal sealed class UnknownOptionSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : MultiplayerSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition =
        Define("unknown-options", "A request with an option that the action doesn't know fails", [], (h, c, t) => new UnknownOptionSuite(h, c, t));

    public override List<CaseResult> Cases { get; } =
    [
        new("UO01", "Host and join"),
        new("UO02", "A plain action with an unknown option fails and changes nothing"),
        new("UO03", "A wait with an unknown option fails at once, and the next one works"),
        new("UO04", "A condition's option is unknown to a wait for another condition"),
        new("UO05", "An unknown option of the case pack's own action and condition fails"),
        new("UO06", "An option that the action knows but doesn't need passes"),
        new("UO07", "An action without a request is not judged by the request before it"),
    ];

    public override async Task RunAsync()
    {
        await Step("UO01", async () =>
        {
            var joined = await Connect(ConfigSync.Off);
            await host.InvokeAsync("pause", ct);
            await WaitPair(p => p.All(MultiplayerAcceptance.Paused), PauseGraceSeconds);
            return joined;
        });
        await Step("UO02", PlainAsync);
        await Step("UO03", () => WaitFailsAsync("ticks", new JsonObject { ["count"] = 100, ["witin"] = 50 }, "witin"));
        // "later" belongs to one of the case pack's conditions.
        await Step("UO04", () => WaitFailsAsync("ticks", new JsonObject { ["count"] = 100, ["later"] = 50 }, "later"));
        await Step("UO05", async () => new JsonObject
        {
            ["option"] = await FailsAsync(client, "ask condition", new JsonObject { ["until"] = "never", ["clock"] = "map" }, "clock"),
            ["condition's option"] = await FailsAsync(client, "ask condition",
                new JsonObject { ["until"] = "orders", ["cuont"] = 1 }, "cuont"),
        });
        await Step("UO06", async () => new JsonObject
        {
            // Used for a frame only.
            ["spawn"] = (await host.RequestAsync("spawn", "spawned", new JsonObject { ["name"] = "wood", ["def"] = "WoodLog", ["materials"] = 2 }, ct)).DeepClone(),
            // Read only in the game that "role" names.
            ["condition"] = (await client.RequestAsync("ask condition", "condition_asked",
                new JsonObject { ["until"] = "ticks, later on one game", ["role"] = "host", ["count"] = 0, ["later"] = 50 }, ct)).DeepClone(),
        });
        await Step("UO07", async () =>
        {
            var failure = await FailsAsync(host, "resume at", new JsonObject { ["speed"] = "Normal", ["sped"] = "Fast" }, "sped");
            // The file with the request above is still there.
            await host.InvokeAsync("pause", ct);
            return failure;
        });
    }

    private async Task<JsonNode> PlainAsync()
    {
        var failure = await FailsAsync(host, "spawn", new JsonObject { ["name"] = "steel", ["def"] = "Steel", ["cout"] = 5 }, "cout");
        // The name is still free, so nothing was spawned.
        var spawned = await host.RequestAsync("spawn", "spawned", new JsonObject { ["name"] = "steel", ["def"] = "Steel", ["count"] = 5 }, ct);
        return new JsonObject { ["failure"] = failure, ["spawned"] = spawned.DeepClone() };
    }

    private async Task<JsonNode> WaitFailsAsync(string until, JsonObject with, string unknown)
    {
        var before = await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
        string message;
        try
        {
            await RunUntilExactAsync(until, with);
            throw new CaseFailure($"The wait passed with the unknown option \"{unknown}\"");
        }
        catch (CaseFailure e) when (Names(e.Message, "run until exact", unknown))
        {
            message = e.Message;
        }
        var after = await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
        for (var i = 0; i < 2; i++)
            if ((int)before[i]["world_ticks"]! != (int)after[i]["world_ticks"]!)
                throw new CaseFailure("The games ran although the wait was refused", new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) });
        return new JsonObject { ["failure"] = message, ["next"] = await RunUntilExactAsync("ticks", new JsonObject { ["count"] = 10 }) };
    }

    private async Task<JsonNode> FailsAsync(Peer peer, string action, JsonObject request, string unknown)
    {
        try
        {
            // No event ever has this name, so an action that runs fails the case by its timeout.
            await peer.RequestAsync(action, "nothing", request, ct, timeoutSeconds: 5);
        }
        catch (InvalidOperationException e) when (Names(e.Message, action, unknown))
        {
            return e.Message;
        }
        catch (TimeoutException)
        {
        }
        throw new CaseFailure($"\"Live: {action}\" took the unknown option \"{unknown}\"");
    }

    private static bool Names(string message, string action, string unknown) =>
        message.Contains($"\"Live: {action}\" knows no option \"{unknown}\"");
}
