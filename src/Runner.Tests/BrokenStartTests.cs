using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>A game whose .NET runtime could not add the fields its mods ask for is started again.</summary>
public class BrokenStartTests
{
    private const string Broken = "22:57:05 ERROR Field injection: batch failed permanently (Verb.MVCFManagedVerb297, Pawn.MVCFVerbManager314, "
        + "...): System.NotSupportedException: WaylithClr.FieldInjection: the GC in use can't migrate instances";

    // The same failure for a reason of the mod's own.
    private const string ModError = "22:57:05 ERROR Field injection: batch failed permanently (Verb.MVCFManagedVerb297): "
        + "System.NotSupportedException: WaylithClr.FieldInjection: a field with that name and type already exists on the declaring type";

    private string run = null!;
    private Journal journal = null!;

    [SetUp]
    public void SetUp()
    {
        run = Path.Combine(Path.GetTempPath(), "livetest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        journal = new Journal(Path.Combine(run, "journal.json"), TextWriter.Null);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(run, recursive: true);

    /// <summary>Answers as a game that is ready, but only once the log says <see cref="Done"/>.</summary>
    private sealed class Api : IDisposable
    {
        private readonly HttpListener listener = new();

        public string Done { get; set; } = "start is done";

        public Api(Peer peer)
        {
            listener.Prefixes.Add($"http://localhost:{peer.ApiPort}/");
            listener.Start();
            _ = Task.Run(async () =>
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
                    var ready = peer.LogContains(Done);
                    context.Response.Close(Encoding.UTF8.GetBytes(new JsonObject { ["success"] = ready }.ToJsonString()), willBlock: true);
                }
            });
        }

        public void Dispose() => listener.Close();
    }

    /// <summary>
    /// A stand-in for the game: each start writes the variable a restart was given and its arguments, and its garbage
    /// collection setting to a file of its own. Then it logs its number, the line for that start and that it is done, and
    /// runs until it is stopped. Later starts repeat the last line.
    /// </summary>
    private GameInstall FakeGame(params string[] lines)
    {
        for (var i = 0; i < lines.Length; i++) File.WriteAllText(Path.Combine(run, $"line{i + 1}"), lines[i] + Environment.NewLine);
        var shell = $"""
            #!/bin/sh
            cd "$(dirname "$0")"
            echo "$DOTNET_gcConcurrent" >> collections
            echo "$MP_RESTART $*" >> starts
            n=$(wc -l < starts | tr -d ' ')
            [ $n -gt {lines.Length} ] && n={lines.Length}
            echo "begin $(wc -l < starts | tr -d ' ')"
            cat "line$n"
            echo "start is done"
            exec sleep 120
            """;
        // The same for Windows, where ping does the waiting.
        var batch = $"""
            @echo off
            cd /d "%~dp0"
            >>collections echo(%DOTNET_gcConcurrent%
            >>starts echo %MP_RESTART% %*
            for /f %%c in ('type starts ^| %SystemRoot%\System32\find.exe /c /v ""') do set all=%%c
            set n=%all%
            if %n% GTR {lines.Length} set n={lines.Length}
            echo begin %all%
            type line%n%
            echo start is done
            %SystemRoot%\System32\ping.exe -n 120 127.0.0.1 >nul 2>&1

            """;
        var script = Path.Combine(run, OperatingSystem.IsWindows() ? "game.cmd" : "game.sh");
        File.WriteAllText(script, OperatingSystem.IsWindows() ? batch.ReplaceLineEndings("\r\n") : shell);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new GameInstall(run, script, Path.Combine(run, "Mods"), "1.7", []);
    }

    private Peer NewPeer(bool headless = false) => new("client", run, journal, []) { Headless = headless };

    private string[] Starts => File.ReadAllLines(Path.Combine(run, "starts"));

    /// <summary>A log's text with the same line ends on every system.</summary>
    private static string LogText(string path) => File.ReadAllText(path).Replace("\r", "");

    private static Task WaitReady(Peer peer) => peer.WaitReadyAsync(playing: false, TimeSpan.FromSeconds(30), CancellationToken.None);

    [TestCase(Broken, true)]
    [TestCase(ModError, false)]
    [TestCase("22:57:05 ERROR Field injection: batch failed permanently (Verb.MVCFManagedVerb297)", false)]
    [TestCase("22:57:05 ERROR Field injection: WaylithClr.FieldInjection: the GC in use can't migrate instances", false)]
    public void OnlyTheRuntimesRefusalIsABrokenStart(string line, bool broken) => Assert.That(Peer.IsBrokenStart(line), Is.EqualTo(broken));

    [Test]
    public async Task ABrokenStartIsStartedAgainAndItsLogIsSetAside()
    {
        var game = FakeGame(Broken, "healthy");
        using var peer = NewPeer();
        using var api = new Api(peer);
        peer.Launch(game, run, "Client", ["-quicktest"]);
        try
        {
            await WaitReady(peer);
        }
        finally
        {
            Run.StopGames([peer], journal, TimeSpan.FromSeconds(10));
        }
        Assert.That(Starts, Has.Length.EqualTo(2));
        Assert.That(Starts[1], Is.EqualTo(Starts[0]), "the arguments of both starts");
        Assert.That(LogText(peer.LogPath), Is.EqualTo("begin 2\nhealthy\nstart is done\n"));
        Assert.That(peer.BrokenLogs, Is.EqualTo(new[] { Path.Combine(run, "client.broken-1.log") }));
        Assert.That(LogText(peer.BrokenLogs[0]), Does.StartWith("begin 1\n" + Broken));
    }

    [TestCase("healthy")]
    [TestCase(ModError)]
    public async Task AnyOtherStartIsLeftAlone(string line)
    {
        var game = FakeGame(line);
        using var peer = NewPeer();
        using var api = new Api(peer);
        peer.Launch(game, run, "Client", []);
        try
        {
            await WaitReady(peer);
        }
        finally
        {
            Run.StopGames([peer], journal, TimeSpan.FromSeconds(10));
        }
        Assert.That(Starts, Has.Length.EqualTo(1));
        Assert.That(peer.BrokenLogs, Is.Empty);
        Assert.That(LogText(peer.LogPath), Does.Contain(line));
    }

    [Test]
    public void AGameThatStaysBrokenEndsAsASetupErrorThatNamesTheCause()
    {
        var game = FakeGame(Broken);
        using var peer = NewPeer();
        using var api = new Api(peer);
        peer.Launch(game, run, "Client", []);
        try
        {
            var e = Assert.ThrowsAsync<SetupException>(() => WaitReady(peer));
            Assert.That(e!.Message, Does.Contain("The client game started broken 3 times in a row").And.Contain("can't migrate instances"));
        }
        finally
        {
            Run.StopGames([peer], journal, TimeSpan.FromSeconds(10));
        }
        Assert.That(Starts, Has.Length.EqualTo(Peer.MaxStarts));
        // The last start's lines stay in the game's log, which the message names.
        Assert.That(peer.BrokenLogs, Has.Count.EqualTo(Peer.MaxStarts - 1));
        Assert.That(LogText(peer.LogPath), Does.StartWith("begin 3\n"));
    }

    [Test]
    public async Task ARestartThatIsBrokenKeepsItsEnvironmentAndTheLogBeforeIt()
    {
        var game = FakeGame("healthy", Broken, "healthy again");
        using var peer = NewPeer();
        using var api = new Api(peer);
        peer.Launch(game, run, "Client", []);
        try
        {
            await WaitReady(peer);
            // The first start's lines are still in the log, and its game answers no more.
            api.Done = "healthy again";
            // The variable is what a mod hands the game it restarts itself.
            await peer.RestartAsync(new Dictionary<string, string> { ["MP_RESTART"] = "join" }, CancellationToken.None);
        }
        finally
        {
            Run.StopGames([peer], journal, TimeSpan.FromSeconds(10));
        }
        Assert.That(Starts.Select(s => s.Split(' ')[0]), Is.EqualTo(new[] { "", "join", "join" }));
        Assert.That(LogText(peer.LogPath), Is.EqualTo("begin 1\nhealthy\nstart is done\nbegin 3\nhealthy again\nstart is done\n"));
        Assert.That(LogText(peer.BrokenLogs.Single()), Does.StartWith("begin 2\n" + Broken));
    }

    /// <summary>What a start gets for <see cref="Peer.BackgroundGcVariable"/>: the tester's value, or 0 when headless.</summary>
    private static string Collections(bool headless) =>
        Environment.GetEnvironmentVariable(Peer.BackgroundGcVariable) ?? (headless ? "0" : "");

    [TestCase(true)]
    [TestCase(false)]
    public async Task AGameStartedLaterAndStartedAgainGetsTheSameCollectionSetting(bool headless)
    {
        var game = FakeGame(Broken, "healthy");
        using var peer = NewPeer(headless);
        using var api = new Api(peer);
        peer.Prepare(game, run, "Client");
        peer.LaunchLater([], new Dictionary<string, string>());
        try
        {
            await WaitReady(peer);
        }
        finally
        {
            Run.StopGames([peer], journal, TimeSpan.FromSeconds(10));
        }
        Assert.That(File.ReadAllLines(Path.Combine(run, "collections")), Is.EqualTo(new[] { Collections(headless), Collections(headless) }));
    }

    [Test]
    public async Task ALaunchsOwnCollectionSettingWinsAlsoWhenItIsStartedAgain()
    {
        var game = FakeGame(Broken, "healthy");
        using var peer = NewPeer(headless: true);
        using var api = new Api(peer);
        peer.Prepare(game, run, "Client");
        peer.LaunchLater([], new Dictionary<string, string> { [Peer.BackgroundGcVariable] = "own" });
        try
        {
            await WaitReady(peer);
        }
        finally
        {
            Run.StopGames([peer], journal, TimeSpan.FromSeconds(10));
        }
        Assert.That(File.ReadAllLines(Path.Combine(run, "collections")), Is.EqualTo(new[] { "own", "own" }));
    }

    [Test]
    public async Task TheReportNamesAGameThatWasStartedAgain()
    {
        var game = FakeGame(Broken, "healthy");
        using var host = new Peer("host", run, journal, []);
        using var client = NewPeer();
        using var api = new Api(client);
        client.Launch(game, run, "Client", []);
        try
        {
            await WaitReady(client);
        }
        finally
        {
            Run.StopGames([client], journal, TimeSpan.FromSeconds(10));
        }
        var environment = new JsonObject();
        Run.DescribeRestarts(environment, [host]);
        Assert.That(environment, Is.Empty);
        Run.DescribeRestarts(environment, [host, client]);
        Assert.That((string?)environment["started_again"], Does.StartWith("client (client.broken-1.log): "));

        var report = new Report { Name = "My Mod", RunDir = run, Cases = [], Evidence = [], Environment = environment };
        report.CollectLogErrors([client], [], []);
        Assert.That(report.LogErrors, Is.Empty, "the broken start's errors are not the healthy game's");
        using var zip = System.IO.Compression.ZipFile.OpenRead(report.Write([client]));
        Assert.That(zip.Entries.Select(e => e.Name), Does.Contain("client.broken-1.log").And.Contain("client.log"));
    }
}
