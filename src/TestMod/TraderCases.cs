using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LudeonTK;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace LiveTests;

// Traders a case brings, as the storyteller would: a caravan that walks in, or a ship in orbit. A caravan's trader is a
// named thing like any other pawn; a ship is no thing, so it is named here.
public static partial class Actions
{
    /// <summary>
    /// Brings "name", a trader of "kind" (a TraderKindDef), on every peer, through the game's own incident: an orbital kind
    /// comes as a ship, any other as a caravan of the first faction that sends one and is not hostile, which walks in from
    /// the map's edge. "name" is then the ship, or the pawn of the caravan to trade with. It comes to the map named "map",
    /// by default the home map. "stock" lists how many of a def the trader has at least, by def: what the game gave it is
    /// topped up. The trader must deal in that def. "arrived" says whether the incident happened.
    /// For example {"name": "trader", "kind": "Caravan_Outlander_BulkGoods", "stock": {"Steel": 100}}.
    /// </summary>
    [DebugAction(Category, "Live: trader", allowedGameStates = AllowedGameStates.Playing)]
    public static void TraderRequest()
    {
        RequireInterface("Bring a trader from the interface; the command it sends runs on every peer");
        var request = Request();
        // Refused here, where the runner sees the failure, rather than inside the command.
        RequireNewTraderName(Str(request, "name"));
        var map = MapByName(Str(request, "map"));
        var kind = DefDatabase<TraderKindDef>.GetNamedSilentFail(Str(request, "kind") ?? "");
        if (kind == null || !kind.orbital && CaravanFaction(kind, map) == null)
        {
            var possible = DefDatabase<TraderKindDef>.AllDefs.Where(k => k.orbital || CaravanFaction(k, map) != null).Select(k => k.defName);
            Require(false, (kind == null ? $"No trader kind {Str(request, "kind")}" : $"No faction sends a {kind.defName} caravan to this map")
                + $"; those that can come are: {LabelledOptions.Names(possible)}");
        }
        var stock = CountsByDef(request, "stock");
        foreach (var (def, count) in stock)
        {
            Require(count > 0, $"stock says how many {def.defName} the trader has at least, not {count}");
            Require(def.stackLimit > 1, $"{def.defName} does not stack, so it cannot be topped up");
            Require(kind.WillTrade(def), $"{kind.defName} does not trade {def.defName}");
        }
        BringTrader(map, Str(request, "name"), kind.defName, stock.Select(s => s.Def.defName).ToArray(), stock.Select(s => s.Count).ToArray());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void BringTrader(Map map, string name, string kindName, string[] stockDefs, int[] stockCounts)
    {
        RequireSynchronized("Bringing a trader must be synchronized");
        RequireNewTraderName(name);
        var kind = DefDatabase<TraderKindDef>.GetNamed(kindName);
        var incident = kind.orbital ? IncidentDefOf.OrbitalTraderArrival : IncidentDefOf.TraderCaravanArrival;
        var parms = StorytellerUtility.DefaultParmsNow(incident.category, map);
        parms.forced = true;
        parms.traderKind = kind;
        if (!kind.orbital) parms.faction = CaravanFaction(kind, map);
        ITrader trader = null;
        if (incident.Worker.TryExecute(parms))
            // The one that came last: a case may bring several of a kind.
            trader = kind.orbital
                ? map.passingShipManager.passingShips.OfType<TradeShip>().LastOrDefault(s => s.def == kind)
                : map.mapPawns.AllPawnsSpawned.Where(p => p.trader?.traderKind == kind && p.GetLord()?.LordJob is LordJob_TradeWithColony)
                    .OrderBy(p => p.thingIDNumber).LastOrDefault();
        if (trader != null)
            foreach (var (def, count) in stockDefs.Zip(stockCounts, (d, c) => (d, c)))
                TopUp(trader, DefDatabase<ThingDef>.GetNamed(def), count);
        if (trader is TradeShip ship) Named.ships[name] = ship.GetUniqueLoadID();
        else if (trader is Pawn pawn) Named.ids[name] = pawn.thingIDNumber;
        Emit("trader", new
        {
            name, arrived = trader != null, kind = kindName, ship = trader is TradeShip, trader = trader?.TraderName,
            faction = trader?.Faction?.GetUniqueLoadID(),
        });
    }

    private static void RequireNewTraderName(string name) =>
        Require(name != null && !Named.ids.ContainsKey(name) && !Named.ships.ContainsKey(name), $"{name ?? "A trader without a name"} already exists");

    // Always the same one, so that a suite's trader does not change with what was random before it.
    private static Faction CaravanFaction(TraderKindDef kind, Map map)
    {
        var worker = IncidentDefOf.TraderCaravanArrival.Worker;
        var parms = new IncidentParms { target = map };
        return Find.FactionManager.AllFactions.Where(f => f.def.caravanTraderKinds.Contains(kind)
                && worker is IncidentWorker_TraderCaravanArrival arrival && arrival.FactionCanBeGroupSource(f, parms))
            .OrderBy(f => f.loadID).FirstOrDefault();
    }

    private static void TopUp(ITrader trader, ThingDef def, int count)
    {
        var stacks = trader.Goods.Where(t => t.def == def).ToList();
        var missing = count - stacks.Sum(t => t.stackCount);
        if (missing <= 0) return;
        if (stacks.Count > 0)
        {
            // A trader's stacks may be larger than a stack on the ground.
            stacks[0].stackCount += missing;
            return;
        }
        var thing = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
        thing.stackCount = missing;
        var owner = trader is TradeShip ship ? ship.GetDirectlyHeldThings()
            : ((Pawn)trader).GetLord().ownedPawns.First(p => p.GetTraderCaravanRole() == TraderCaravanRole.Carrier).inventory.innerContainer;
        Require(owner.TryAdd(thing, canMergeWithExistingStacks: false), $"{trader.TraderName} did not take {missing} {def.defName}");
    }

    // An object of counts by ThingDef name, such as {"Steel": 50}; empty when the request has none.
    private static List<(ThingDef Def, int Count)> CountsByDef(JsonElement request, string name)
    {
        var counts = new List<(ThingDef, int)>();
        if (!request.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return counts;
        Require(value.ValueKind == JsonValueKind.Object, $"{name} holds counts by def, such as {{\"Steel\": 50}}, not {value.GetRawText()}");
        foreach (var entry in value.EnumerateObject())
        {
            var def = DefDatabase<ThingDef>.GetNamedSilentFail(entry.Name);
            Require(def != null, $"No ThingDef {entry.Name}");
            Require(entry.Value.ValueKind == JsonValueKind.Number && entry.Value.TryGetInt32(out _),
                $"{name} of {entry.Name} is a whole number, not {entry.Value.GetRawText()}");
            counts.Add((def, entry.Value.GetInt32()));
        }
        return counts;
    }

    // The ship a name was given to, null when the name is no ship's or the ship has left.
    private static TradeShip NamedShip(string name) => name != null && Named.ships.TryGetValue(name, out var id)
        ? Find.Maps.SelectMany(m => m.passingShipManager.passingShips).OfType<TradeShip>().FirstOrDefault(s => s.GetUniqueLoadID() == id)
        : null;

    private static object TraderState(string name)
    {
        var known = Named.ids.TryGetValue(name, out var id);
        Require(known || Named.ships.ContainsKey(name), $"No trader named {name}; the named ships are: {LabelledOptions.Names(Named.ships.Keys)}");
        var trader = known ? ById(id) as ITrader : NamedShip(name);
        // A pawn of the player is an ITrader too, but has nothing to trade.
        var goods = trader?.TraderKind == null ? null : trader.Goods.ToList();
        return new
        {
            exists = trader != null, kind = trader?.TraderKind?.defName, can_trade = goods != null && trader.CanTradeNow,
            goods = goods?.GroupBy(t => t.def.defName).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(t => t.stackCount)),
            stacks = goods?.OrderBy(t => t.thingIDNumber).ToDictionary(ThingName, t => t.stackCount),
        };
    }

    // Every stack of a def that a colony has on a map: on the ground, on or in a player's pawn or building, and in a drop
    // pod on its way. What other factions' pawns and ships carry is not the colony's.
    private static object ColonyItems(string defName)
    {
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
        Require(def != null, $"No ThingDef {defName}");
        var found = new List<(Map Map, Thing Thing)>();
        foreach (var map in Find.Maps)
        {
            var things = new List<Thing>();
            ThingOwnerUtility.GetAllThingsRecursively(map, ThingRequest.ForDef(def), things,
                passCheck: holder => holder is not PassingShip && holder is not Pawn { Faction: not { IsPlayer: true } });
            found.AddRange(things.Select(t => (map, t)));
        }
        return new
        {
            count = found.Sum(f => f.Thing.stackCount),
            stacks = found.OrderBy(f => f.Thing.thingIDNumber).ToDictionary(f => ThingName(f.Thing), f => (object)new
            {
                count = f.Thing.stackCount, map = f.Map.uniqueID, at = f.Thing.PositionHeld.ToString(),
                held_by = f.Thing.Spawned ? null : f.Thing.SpawnedParentOrMe is { } holder ? ThingName(holder) : f.Thing.ParentHolder?.ToString(),
            }),
        };
    }
}
