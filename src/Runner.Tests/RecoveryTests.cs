using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>Bringing the client back after a failed case, with fake RIMAPIs in place of the two games.</summary>
public class RecoveryTests
{
    /// <summary>Its one case fails; then it brings the client back, as a suite that goes on after a failure does.</summary>
    private sealed class Probe(Peer host, Peer client) : MultiplayerSuite(host, client, CancellationToken.None)
    {
        public override List<CaseResult> Cases { get; } = [new("REC01", "a case that fails"), new("REC02", "the next case")];

        public override async Task RunAsync()
        {
            try
            {
                await Step("REC01", () => throw new CaseFailure("Peers did not converge"));
            }
            catch (CaseFailure)
            {
                await ResyncClientAsync();
            }
        }
    }

    /// <summary>A game that lists every action, writes <paramref name="answer"/>'s event for one that runs, and refuses it on null.</summary>
    private sealed class FakeGame : IAsyncDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task serving;

        public List<string> Ran { get; } = [];

        public FakeGame(Peer peer, Func<string, (string Phase, JsonObject Data)?> answer)
        {
            listener.Prefixes.Add($"http://localhost:{peer.ApiPort}/");
            listener.Start();
            serving = Task.Run(async () =>
            {
                while (true)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await listener.GetContextAsync();
                    }
                    catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                    {
                        return;
                    }
                    var body = new JsonObject { ["success"] = true };
                    if (context.Request.HttpMethod == "POST")
                    {
                        var action = context.Request.QueryString["id"]!["Live: ".Length..];
                        Ran.Add(action);
                        if (answer(action) is var (phase, data))
                            File.AppendAllText(peer.LogPath, "[LIVE] " + new JsonObject { ["phase"] = phase, ["data"] = data }.ToJsonString() + "\n");
                        else
                        {
                            context.Response.StatusCode = 500;
                            body = new JsonObject { ["success"] = false, ["errors"] = new JsonArray("refused") };
                        }
                    }
                    else
                    {
                        var name = context.Request.QueryString["filter"];
                        body["data"] = new JsonObject
                        {
                            ["actions"] = new JsonArray(new JsonObject
                            {
                                ["id"] = name, ["name"] = name, ["category"] = Peer.Category, ["assembly"] = Peer.Assembly, ["is_runnable"] = true,
                            }),
                        };
                    }
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body.ToJsonString()));
                    context.Response.Close();
                }
            });
        }

        public async ValueTask DisposeAsync()
        {
            listener.Stop();
            await serving.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private const string
        InTheGame = """{"connected":true,"entry_scene":false,"players":["client","host"]}""",
        TimedOut = """{"connected":false,"entry_scene":false,"players":null}""",
        Joining = """{"connected":false,"entry_scene":true,"players":[]}""";

    private static JsonObject HostSnapshot(bool clientPlays) => new()
    {
        ["connected"] = true, ["accepting"] = true, ["reload_reconstructed"] = true, ["world_paused"] = true,
        ["maps"] = new JsonArray(new JsonObject { ["paused"] = true }),
        ["players"] = clientPlays ? new JsonArray("client", "host") : new JsonArray("host"),
    };

    /// <summary>
    /// Runs the probe, as the runner does, on a client that reports <paramref name="snapshot"/>, or fails to when it is null,
    /// and returns what the client's game was asked to do and the report. No game was started, so the recovery always ends
    /// where it restarts the client's.
    /// </summary>
    private static async Task<(List<string> Client, Report Report)> Recover(string? snapshot, bool refusesToLeave = false)
    {
        var run = Path.Combine(Path.GetTempPath(), "livetest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        try
        {
            var journal = new Journal(Path.Combine(run, "journal.json"), TextWriter.Null);
            using var host = new Peer("host", run, journal, []);
            using var client = new Peer("client", run, journal, []);
            var plays = snapshot == InTheGame && !refusesToLeave;
            await using var hostGame = new FakeGame(host, action => action switch
            {
                "snapshot" => ("snapshot", HostSnapshot(plays)),
                "arm reload" => ("reload_armed", new JsonObject()),
                _ => (action, new JsonObject()),
            });
            await using var clientGame = new FakeGame(client, action =>
            {
                if (action == "snapshot") return snapshot == null ? null : ("snapshot", JsonNode.Parse(snapshot)!.AsObject());
                // As the test mod does: only a game in a session has something to disconnect.
                if (action != "disconnect" || !plays) return null;
                plays = false;
                return ("disconnected", new JsonObject());
            });
            var suite = new Probe(host, client);
            var report = new Report
            {
                Name = "My Mod", RunDir = run, Cases = suite.Cases, Evidence = [], Environment = new JsonObject(),
            };
            await Run.RunCasesAsync(suite, report, verbose: false, CancellationToken.None);
            report.Write([]);
            Assert.That(File.Exists(Path.Combine(run, "report.md")) && File.Exists(Path.Combine(run, "report.json")), Is.True);
            return (clientGame.Ran, report);
        }
        finally
        {
            Directory.Delete(run, recursive: true);
        }
    }

    private const string Restarted = "Unexpected error: The client game was never started";

    [TestCase(TimedOut, TestName = "AClientThatIsAlreadyDisconnectedIsRestartedWithoutADisconnect")]
    [TestCase(Joining, TestName = "AClientStillJoiningFromTheMainMenuIsRestartedWithoutADisconnect")]
    [TestCase(null, TestName = "AClientThatGivesNoSnapshotIsRestartedWithoutADisconnect")]
    public async Task AClientThatCannotLeaveIsRestarted(string? snapshot)
    {
        var (client, report) = await Recover(snapshot);
        Assert.That(client, Is.EqualTo(new[] { "snapshot" }));
        Assert.That(report.Error, Is.EqualTo(Restarted));
    }

    [TestCase(false, TestName = "AClientInTheGameLeavesItBeforeItIsRestarted")]
    [TestCase(true, TestName = "AClientThatRefusesToLeaveIsRestartedAllTheSame")]
    public async Task AClientInTheGameIsAskedToLeave(bool refuses)
    {
        var (client, report) = await Recover(InTheGame, refuses);
        Assert.That(client, Is.EqualTo(new[] { "snapshot", "disconnect" }));
        Assert.That(report.Error, Is.EqualTo(Restarted));
    }

    [Test]
    public async Task AFailedRecoveryStillReportsTheCasesThatRan()
    {
        var (_, report) = await Recover(TimedOut);
        Assert.That(report.Status, Is.EqualTo("FAIL"));
        Assert.That(report.Cases.Select(c => (c.Id, c.Status, c.Detail)),
            Is.EqualTo(new[] { ("REC01", "FAIL", "Peers did not converge"), ("REC02", "NOT RUN", null) }));
    }
}
