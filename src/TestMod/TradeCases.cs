using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LiveTests;

// A trade as a player makes it: a colonist is sent to the trader, counts are set in the trade window, and the deal is
// accepted. The window's buttons only work while it draws, so counts and the deal go through what they call.
public static partial class Actions
{
    /// <summary>A trade that is open in this game, with the deal its window shows.</summary>
    internal sealed class OpenTrade
    {
        public ITrader Trader;
        public Pawn Negotiator;
        public TradeDeal Deal;
        public bool GiftMode;
        /// <summary>What a module keeps for it, such as Multiplayer's session.</summary>
        public object Session { get; set; }
    }

    // Vanilla has one trade, that of its window. A module that keeps trades of its own replaces these.
    internal static Func<List<OpenTrade>> OpenTrades = WindowTrades;
    /// <summary>Does the work with this trade as the game's current one, which prices are read from.</summary>
    internal static Action<OpenTrade, Action> InTrade = (_, work) => work();
    /// <summary>Sets rows of the current trade to a count, as the window does.</summary>
    internal static Action<OpenTrade, List<(Tradeable Row, int Count)>> SetTradeRows = (_, rows) =>
    {
        foreach (var (row, count) in rows) row.AdjustTo(count);
    };
    /// <summary>Accepts the current trade, as the window's button does.</summary>
    internal static Action<OpenTrade> AcceptDeal = AcceptInWindow;

    /// <summary>
    /// One step of a trade with the named trader "trader" (see <c>Live: trader</c>), from the interface of the player who
    /// asks. A trade takes three requests:
    /// "negotiator", a named colonist: orders it to trade, by the right-click menu's own option at the trader, or at the
    /// comms console named "console" for a ship. The trade opens once the colonist is there, in the snapshot's "trades";
    /// "counts", by def: sets how many to buy (more than 0) or sell (less than 0) in the open trade, over the def's rows in
    /// their order when it has several, such as one per quality;
    /// "accept": true: accepts the deal, which closes the trade. A deal without counts closes it too, and moves nothing.
    /// Either player of the negotiator's colony can take each step. In a multiplayer game wait until the trade is open, or
    /// has its counts, in both games before the next one. Fails with the reason when the game would do nothing: no option to
    /// trade, no powered trade beacon for a ship, too few goods, or a price the colony cannot pay. "paid" is the silver the
    /// colony pays, less than 0 when it gets some; "trader_short" says that the trader pays less than the price, all it
    /// has, which the window asks the player to confirm.
    /// For example {"trader": "trader", "counts": {"Steel": 50}}.
    /// </summary>
    [DebugAction(Category, "Live: trade", allowedGameStates = AllowedGameStates.Playing)]
    public static void Trade()
    {
        RequireInterface("Trade from the interface, like a player");
        var request = Request();
        var name = Str(request, "trader");
        Require(name != null, "Say which named trader to trade with, with \"trader\"");
        var counts = CountsByDef(request, "counts");
        var negotiator = Str(request, "negotiator");
        Require((negotiator != null ? 1 : 0) + (counts.Count > 0 ? 1 : 0) + (Flag(request, "accept") ? 1 : 0) == 1,
            "A request takes one step: \"negotiator\", \"counts\" or \"accept\"");
        if (negotiator != null)
        {
            OrderTrade(name, negotiator, Str(request, "console"));
            return;
        }
        var trades = OpenTrades();
        var trade = trades.FirstOrDefault(t => TraderNameOf(t.Trader) == name);
        Require(trade != null, $"No trade with {name} is open in this game; the open ones are with: {LabelledOptions.Names(trades.Select(t => TraderNameOf(t.Trader)))}");
        Require(trade.Negotiator.Faction == Faction.OfPlayer, $"{ThingName(trade.Negotiator)} trades for another colony, whose player has the window's buttons");
        Require(!trade.GiftMode, $"{ThingName(trade.Negotiator)} offers {name} gifts, not a trade");
        InTrade(trade, () =>
        {
            if (counts.Count > 0) SetTradeCounts(trade, name, counts);
            else AcceptTrade(trade, name);
        });
    }

    private static void OrderTrade(string name, string negotiatorName, string consoleName)
    {
        var negotiator = NamedPawn(negotiatorName);
        Require(negotiator.IsColonistPlayerControlled, $"{negotiatorName} is not a colonist this player can order");
        var isShip = Named.ships.ContainsKey(name);
        Require(isShip == (consoleName != null), isShip
            ? $"{name} is a ship: name the comms console to call it from with \"console\""
            : $"{name} is no ship, so the negotiator walks to it: leave out \"console\"");
        var ship = NamedShip(name);
        Require(!isShip || ship != null, $"The ship {name} has left");
        var target = NamedThing(consoleName ?? name);
        Require(target is { Spawned: true } && target.Map == negotiator.Map, $"{consoleName ?? name} is not on {negotiatorName}'s map");
        // The game would only show a message.
        Require(!isShip || Building_OrbitalTradeBeacon.AllPowered(ship.Map).Any(), $"A trade with {name} needs a powered orbital trade beacon");
        Require(!WorldRendererUtility.WorldSelected, "This peer looks at the world; switch it to a map with \"view\" first");
        SelectAlone(negotiator);
        Require(Find.CurrentMap == negotiator.Map, $"This peer does not look at {negotiatorName}'s map");
        var options = FloatMenuMakerMap.GetOptions([negotiator], target.TrueCenter(), out _);
        var (key, text) = isShip ? ("CallOnRadio", ship.GetCallLabel()) : ("TradeWith", target.LabelShort);
        var option = options[LabelledOptions.Pick(options.Select(o => o.Label).ToArray(), key, text, $"for {negotiatorName} at {consoleName ?? name}",
            LabelMatches, OptionKeys)];
        Require(!option.Disabled, $"\"{option.Label}\" is disabled");
        option.Chosen(colonistOrdering: true, null);
        Emit("trade_ordered", new { trader = name, negotiator = negotiatorName, console = consoleName, picked = option.Label });
    }

    private static void SetTradeCounts(OpenTrade trade, string name, List<(ThingDef Def, int Count)> counts)
    {
        var changes = new List<(Tradeable, int)>();
        foreach (var (def, count) in counts)
        {
            var rows = Rows(trade.Deal).Where(r => r.ThingDef == def).ToList();
            Require(rows.Count > 0, $"Neither {name} nor the colony has {def.defName} to trade");
            Require(!rows[0].IsCurrency, $"{def.defName} is what the trade is paid in; its count follows from the others");
            Require(rows[0].TraderWillTrade, $"{name} does not trade {def.defName}");
            var parts = TradeCounts.Spread(def.defName, count, rows.Select(r => (r.CountHeldBy(Transactor.Trader), r.CountHeldBy(Transactor.Colony))).ToList());
            changes.AddRange(rows.Zip(parts, (r, p) => (r, p)));
        }
        SetTradeRows(trade, changes);
        Emit("trade_counts", new { trader = name, counts = counts.ToDictionary(c => c.Def.defName, c => c.Count) });
    }

    private static void AcceptTrade(OpenTrade trade, string name)
    {
        // As the window does each time it draws.
        trade.Deal.UpdateCurrencyCount();
        var currency = trade.Deal.CurrencyTradeable;
        Require(currency != null, $"The trade with {name} has nothing to pay with");
        var paid = currency.CountToTransferToDestination;
        Require(currency.CountPostDealFor(Transactor.Colony) >= 0,
            $"The deal costs {paid}, and the colony has {currency.CountHeldBy(Transactor.Colony)} to pay with: only silver in the home "
            + "area or a storage counts, and for a ship silver near a powered trade beacon");
        var accepted = new
        {
            trader = name, negotiator = ThingName(trade.Negotiator), counts = CountsOf(trade), paid,
            trader_short = !trade.Deal.DoesTraderHaveEnoughSilver(),
        };
        AcceptDeal(trade);
        Emit("trade_accepted", accepted);
    }

    // A deal's rows of things; royal favor is one without any, and asking an empty row for its def logs an error.
    private static IEnumerable<Tradeable> Rows(TradeDeal deal) =>
        deal.AllTradeables.Where(r => r.thingsColony.Count + r.thingsTrader.Count > 0);

    // What a trade is set to move, by def, without what pays for it: more than 0 is bought.
    private static Dictionary<string, int> CountsOf(OpenTrade trade) => Rows(trade.Deal)
        .Where(r => r.CountToTransfer != 0 && !r.IsCurrency).GroupBy(r => r.ThingDef.defName).OrderBy(g => g.Key, StringComparer.Ordinal)
        // A gift counts what the colony gives.
        .ToDictionary(g => g.Key, g => g.Sum(r => trade.GiftMode ? -r.CountToTransfer : r.CountToTransfer));

    // The trades open in this game, for the snapshot.
    private static object[] TradesReport() => OpenTrades().Select(t => (object)new
    {
        trader = TraderNameOf(t.Trader), negotiator = ThingName(t.Negotiator), gift = t.GiftMode, counts = CountsOf(t),
    }).ToArray();

    // The name a case gave the trader: a pawn's, a ship's, or that of the settlement a caravan trades with.
    private static string TraderNameOf(ITrader trader) => trader switch
    {
        TradeShip ship => Named.ships.FirstOrDefault(p => p.Value == ship.GetUniqueLoadID()).Key ?? ship.GetUniqueLoadID(),
        Thing thing => ThingName(thing),
        WorldObject worldObject => WorldObjectName(worldObject),
        _ => trader.TraderName,
    };

    private static List<OpenTrade> WindowTrades() => Find.WindowStack.WindowOfType<Dialog_Trade>() == null || !TradeSession.Active ? [] :
    [
        new OpenTrade { Trader = TradeSession.trader, Negotiator = TradeSession.playerNegotiator, Deal = TradeSession.deal, GiftMode = TradeSession.giftMode },
    ];

    private static void AcceptInWindow(OpenTrade trade)
    {
        if (!trade.Deal.TryExecute(out _)) return;
        trade.Negotiator.GetCaravan()?.RecacheInventory();
        Find.WindowStack.WindowOfType<Dialog_Trade>()?.Close(doCloseSound: false);
    }
}
