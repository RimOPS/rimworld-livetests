using LiveTests.Runner;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>The cases the dashboard lists before any game is ready (RIMW-374).</summary>
public class CaseListTests
{
    private string root = null!, runDir = null!, journalFile = null!;

    [SetUp]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), "livetest-" + Guid.NewGuid().ToString("N"));
        runDir = Path.Combine(root, "results", "1");
        journalFile = Path.Combine(root, "journal.json");
        Directory.CreateDirectory(root);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(root, recursive: true);

    private sealed class NamedSuite(IReadOnlyList<Peer> peers, List<CaseResult> cases) : SuiteBase(peers, CancellationToken.None)
    {
        public override List<CaseResult> Cases => cases;

        public override Task RunAsync() => throw new NotSupportedException();
    }

    private static List<CaseResult> Cases(string prefix, int count) =>
        Enumerable.Range(1, count).Select(i => new CaseResult($"{prefix}{i:00}", $"case {i}")).ToList();

    private static SuiteDefinition Suite(string name, string prefix, int count) =>
        new(name, $"The {name} suite", [], [new("host", "Host", true), new("client", "Client", false)],
            (peers, _) => new NamedSuite([peers[0], peers[1]], Cases(prefix, count)));

    private string List(RunStatus status, params SuiteDefinition[] definitions)
    {
        var warnings = new StringWriter();
        Run.ListSuites(status, definitions, runDir, new Journal(journalFile, TextWriter.Null), headless: false, warnings, CancellationToken.None);
        return warnings.ToString();
    }

    // Each suite as the dashboard gets it: its name, then its cases with their status.
    private static string[] Listed(RunStatus status) =>
        status.Snapshot()["suites"]!.AsArray().Select(s => string.Join(" ",
            s!["cases"]!.AsArray().Select(c => $"{c!["id"]}:{c["status"]}").Prepend($"{s["name"]}"))).ToArray();

    [Test]
    public void OneSuiteListsItsCasesAsNotRunAndTouchesNothing()
    {
        var status = new RunStatus();

        Assert.That(List(status, Suite("alpha", "A", 2)), Is.Empty);

        Assert.That(Listed(status), Is.EqualTo(new[] { "alpha A01:NOT RUN A02:NOT RUN" }));
        var snapshot = status.Snapshot();
        Assert.That((string)snapshot["suites"]![0]!["description"]!, Is.EqualTo("The alpha suite"));
        Assert.That((string)snapshot["suites"]![0]!["cases"]![0]!["name"]!, Is.EqualTo("case 1"));
        Assert.That((string)snapshot["phase"]!, Is.EqualTo("setup"));
        Assert.That(snapshot["games"]!.AsArray(), Is.Empty);
        // No game, profile or log, and nothing for the next run to undo.
        Assert.That(Directory.EnumerateFileSystemEntries(root), Is.Empty);
    }

    [Test]
    public void EverySuiteIsListedAndTheCasesThatRunTakeTheSameRows()
    {
        var status = new RunStatus();
        Assert.That(List(status, Suite("alpha", "A", 2), Suite("beta", "B", 1)), Is.Empty);
        Assert.That(Listed(status), Is.EqualTo(new[] { "alpha A01:NOT RUN A02:NOT RUN", "beta B01:NOT RUN" }));

        // The games of the first suite are ready.
        var cases = Cases("A", 2);
        status.SetCases("alpha", cases);
        status.CaseStarted(cases[0]);
        Assert.That(Listed(status), Is.EqualTo(new[] { "alpha A01:RUNNING A02:NOT RUN", "beta B01:NOT RUN" }));
        cases[0].Status = "PASS";
        status.CaseEnded();
        status.CaseStarted(cases[1]);
        Assert.That(Listed(status), Is.EqualTo(new[] { "alpha A01:PASS A02:RUNNING", "beta B01:NOT RUN" }));
    }

    [Test]
    public void ASuiteThatStopsBeforeItsCasesKeepsThem()
    {
        var status = new RunStatus();
        List(status, Suite("alpha", "A", 1), Suite("beta", "B", 1));

        status.SuiteFinished("alpha", "SETUP ERROR", "Missing mods: HugsLib");

        Assert.That(Listed(status), Is.EqualTo(new[] { "alpha A01:NOT RUN", "beta B01:NOT RUN" }));
        Assert.That((string)status.Snapshot()["suites"]![0]!["detail"]!, Is.EqualTo("Missing mods: HugsLib"));
    }

    [Test]
    public void ASuiteThatCannotListItsCasesIsAWarningAndTheOthersAreListed()
    {
        var status = new RunStatus();
        var broken = Suite("broken", "X", 1) with { Create = (_, _) => throw new InvalidOperationException("needs a running game") };

        var warnings = List(status, broken, Suite("beta", "B", 1));

        Assert.That(warnings, Does.StartWith("Warning:").And.Contain("broken").And.Contain("needs a running game"));
        Assert.That(warnings, Does.Not.Contain("beta"));
        Assert.That(Listed(status), Is.EqualTo(new[] { "broken", "beta B01:NOT RUN" }));
    }
}
