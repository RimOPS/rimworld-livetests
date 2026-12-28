using System.Text.Json.Nodes;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

public class TradeTests
{
    private static JsonObject Snapshot(string counts) => JsonNode.Parse(
        $$"""{ "trades": [{ "trader": "other", "counts": { "Steel": 9 } }, { "trader": "trader", "counts": {{counts}} }] }""")!.AsObject();

    [Test]
    public void ATradeIsFoundByItsTrader()
    {
        Assert.That(MultiplayerAcceptance.Trade(Snapshot("{}"), "trader"), Is.Not.Null);
        Assert.That(MultiplayerAcceptance.Trade(Snapshot("{}"), "ship"), Is.Null);
        // A game that joins or loads reports no trades.
        Assert.That(MultiplayerAcceptance.Trade(new JsonObject { ["trades"] = null }, "trader"), Is.Null);
    }

    [Test]
    public void CountsAreThoseOfTheNamedTrade()
    {
        Assert.That(MultiplayerAcceptance.TradeHasCounts(Snapshot("""{ "Steel": 50 }"""), "trader", [("Steel", 50)]), Is.True);
        Assert.That(MultiplayerAcceptance.TradeHasCounts(Snapshot("""{ "Steel": 50 }"""), "trader", [("Steel", 9)]), Is.False);
        Assert.That(MultiplayerAcceptance.TradeHasCounts(Snapshot("""{ "Steel": 50 }"""), "trader", [("Steel", 50), ("Cloth", -5)]), Is.False);
        Assert.That(MultiplayerAcceptance.TradeHasCounts(Snapshot("""{ "Steel": 50 }"""), "ship", [("Steel", 50)]), Is.False);
    }

    [Test]
    public void ACountOfZeroIsNotListed()
    {
        Assert.That(MultiplayerAcceptance.TradeHasCounts(Snapshot("{}"), "trader", [("Steel", 0)]), Is.True);
        Assert.That(MultiplayerAcceptance.TradeHasCounts(Snapshot("""{ "Steel": 50 }"""), "trader", [("Steel", 0)]), Is.False);
    }

    [Test]
    public void ACountIsSpreadOverTheRowsInTheirOrder()
    {
        (int, int)[] rows = [(30, 5), (0, 10), (40, 0)];
        Assert.That(TradeCounts.Spread("Steel", 50, rows), Is.EqualTo(new[] { 30, 0, 20 }));
        Assert.That(TradeCounts.Spread("Steel", -12, rows), Is.EqualTo(new[] { -5, -7, 0 }));
        Assert.That(TradeCounts.Spread("Steel", 0, rows), Is.EqualTo(new[] { 0, 0, 0 }));
    }

    [Test]
    public void MoreThanThereIsFailsWithWhatThereIs()
    {
        (int, int)[] rows = [(30, 5), (10, 1)];
        Assert.That(() => TradeCounts.Spread("Steel", 50, rows), Throws.InvalidOperationException.With.Message.EqualTo("The trader has 40 Steel, not 50 to buy"));
        Assert.That(() => TradeCounts.Spread("Steel", -7, rows), Throws.InvalidOperationException.With.Message.StartsWith("The colony can sell 6 Steel, not 7"));
    }
}
