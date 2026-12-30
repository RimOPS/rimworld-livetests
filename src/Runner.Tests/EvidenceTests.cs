using System.Text.Json.Nodes;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>The list of evidence that all games of a suite write to.</summary>
public class EvidenceTests
{
    [Test]
    public async Task Two_games_asked_at_once_lose_no_entry()
    {
        const int entries = 20_000;
        var dir = Path.Combine(Path.GetTempPath(), "livetest-" + Guid.NewGuid().ToString("N"));
        var journal = new Journal(Path.Combine(dir, "journal.json"), TextWriter.Null);
        var evidence = new JsonArray();
        using var host = new Peer("host", dir, journal, evidence);
        using var client = new Peer("client", dir, journal, evidence);
        using var start = new Barrier(2);
        await Task.WhenAll(new[] { host, client }.Select(peer => Task.Run(() =>
        {
            start.SignalAndWait();
            for (var i = 0; i < entries; i++) peer.Record(new JsonObject { ["peer"] = peer.Role, ["n"] = i });
        })));

        foreach (var role in new[] { "host", "client" })
            Assert.That(evidence.Where(e => (string?)e?["peer"] == role).Select(e => (int)e!["n"]!), Is.EqualTo(Enumerable.Range(0, entries)),
                role + "'s entries, each once and in order");
    }
}
