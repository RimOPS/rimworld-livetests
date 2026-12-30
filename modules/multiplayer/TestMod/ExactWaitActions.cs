using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Client.AsyncTime;
using Multiplayer.Common;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Both games stop themselves at the end of the step in which a condition first holds. The ordinary pause asks the server,
// and the games run on until its command comes back: 24 to 37 ticks at Superfast.
public static partial class Actions
{
    /// <summary>
    /// What "run until exact" can wait for, by name. The outer function gets the request once, when the wait starts, and can
    /// look its things up there; what it returns is asked after every tick of the world and of every map, in both games.
    /// While it is asked, the game's clock is that of the wait's map. It only reads, and only what is the same for every
    /// player: not the map a player looks at, a selection, a window, or Faction.OfPlayer in a game with several colonies.
    /// </summary>
    internal static readonly Dictionary<string, Func<JsonElement, Func<bool>>> ExactConditions = new();

    private const int DefaultWithin = 10_000;

    // Why this game can't wait exactly; null when it can.
    private static string exactRefusal;

    // The state below belongs to one loaded game, which may replay the commands of the one before.
    private static Game exactGame;
    private static ExactReadiness exactReadiness = new();
    private static ExactWait exactWait;
    private static int exactMap;
    private static int exactCancelled = -1;

    // The waits that are over, by ID: plain values, with nothing of the game in them.
    private static readonly Dictionary<int, Dictionary<string, object>> exactResults = new();

    private static void RegisterExactWait()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ExactReady));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ExactCancel));
        ExactConditions["ticks"] = request =>
        {
            var end = Find.TickManager.TicksGame + Int(request, "count", 0);
            return () => Find.TickManager.TicksGame >= end;
        };
        var harmony = new Harmony("rwmt.live-tests.exact-wait");
        exactRefusal = PatchMultiplayer(harmony, typeof(AsyncTimeComp), "Tick", nameof(ExactMapTicked))
            ?? PatchMultiplayer(harmony, typeof(AsyncWorldTimeComp), "Tick", nameof(ExactWorldTicked))
            ?? PatchMultiplayer(harmony, typeof(TickPatch), "DoTick", nameof(ExactStepDone));
        // Only a warning, as a logged error fails every suite, also one that never waits exactly. The wait itself refuses.
        if (exactRefusal != null) Log.Warning("[LIVE] " + exactRefusal);
    }

    // By name, so that a Multiplayer without the method is a message instead of a test mod that doesn't load.
    private static string PatchMultiplayer(Harmony harmony, Type type, string method, string postfix)
    {
        try
        {
            var found = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(m => m.Name == method).ToList();
            if (found.Count != 1)
                return $"This Multiplayer has {found.Count} methods {type.Name}.{method} instead of one, so \"run until exact\" can't stop "
                    + "the games. Adapt ExactWaitActions to this Multiplayer version";
            harmony.Patch(found[0], postfix: new HarmonyMethod(typeof(Actions), postfix));
            return null;
        }
        catch (Exception e)
        {
            return $"\"run until exact\" can't patch Multiplayer's {type.Name}.{method}. Adapt ExactWaitActions to this Multiplayer version: {e}";
        }
    }

    /// <summary>
    /// Runs a paused game at "speed" until "until" holds, one of <see cref="ExactConditions"/> with its own arguments, or
    /// "within" ticks of the map named "map" (the first map without one) are over: 10,000 without it, and 1,000 more than
    /// "count" for "ticks". The runner asks both games at the same
    /// time, with the same request and an "id" that counts up. The wait starts once the commands of both have arrived, so
    /// everything that either player ordered before comes first. Each game pauses itself at the end of the step, and writes
    /// "exact_stopped".
    /// </summary>
    [DebugAction(Category, "Live: run until exact", allowedGameStates = AllowedGameStates.Playing)]
    public static void RunUntilExact()
    {
        Require(exactRefusal == null, exactRefusal);
        RequireInterface("Start a wait from the interface, like a player");
        Require(MP.Client?.State == ConnectionStateEnum.ClientPlaying && !TickPatch.Simulating, "No playing connection, or still catching up");
        Require(MP.GameComp.timeControl == TimeControl.EveryoneControls, "Waiting exactly sets every clock, which needs a game where everyone controls the time");
        var request = Request();
        var until = Str(request, "until");
        Require(until != null && ExactConditions.ContainsKey(until),
            $"Unknown thing to wait for: {until}. There is: {string.Join(", ", ExactConditions.Keys.OrderBy(k => k, StringComparer.Ordinal))}");
        ExactSpeed(request);
        ExactWithin(request);
        MapByName(Str(request, "map"));
        Require(Int(request, "id", -1) >= 0, "The request is missing the wait's id");
        Require(ExactOpen == null, $"Wait {ExactOpen?.Id} is still going on");
        Require(MP.AsyncWorldTime.DesiredTimeSpeed == TimeSpeed.Paused && Find.Maps.All(m => m.AsyncTime().Paused), "The game must be paused");
        ExactReady(Environment.GetEnvironmentVariable("LIVETEST_ROLE"), request.GetRawText());
        Emit("exact_sent", new { timer = TickPatch.Timer });
    }

    /// <summary>Ends the wait with this "id", also one that only one game asked for, and pauses. A later wait goes on.</summary>
    [DebugAction(Category, "Live: cancel exact", allowedGameStates = AllowedGameStates.Playing)]
    public static void CancelExact()
    {
        ExactCancel(Int(Request(), "id", -1));
        Emit("exact_cancelled", new { });
    }

    /// <summary>
    /// This game's result of the wait with this "id", null while it has none, together with its clocks now. A game whose
    /// timer is past the other's stop and that has no result did not see what the other saw. "cancelled" is the last
    /// wait this game was told to end: before it has carried out that command, a stop can still come.
    /// </summary>
    [DebugAction(Category, "Live: exact report", allowedGameStates = AllowedGameStates.Playing)]
    public static void ExactReport()
    {
        var id = Int(Request(), "id", -1);
        ExactNoticeReload();
        Emit("exact_report", new { id, result = exactResults.TryGetValue(id, out var result) ? result : null, cancelled = exactCancelled, timer = TickPatch.Timer, clocks = ExactClocks() });
    }

    private static TimeSpeed ExactSpeed(JsonElement request)
    {
        var name = Str(request, "speed");
        Require(System.Enum.TryParse(name, out TimeSpeed speed)
            && speed is TimeSpeed.Normal or TimeSpeed.Fast or TimeSpeed.Superfast or TimeSpeed.Ultrafast,
            $"\"speed\" is Normal, Fast, Superfast or Ultrafast, not {name}");
        return speed;
    }

    private static int ExactWithin(JsonElement request)
    {
        var count = Int(request, "count", 0);
        var within = Int(request, "within", Str(request, "until") == "ticks" ? count + 1000 : DefaultWithin);
        Require(count >= 0 && within > 0, $"\"count\" and \"within\" are numbers of ticks, not {count} and {within}");
        return within;
    }

    // A wait that is going on. One whose game was loaded again since is over: the new game doesn't know it.
    private static ExactWait ExactOpen
    {
        get
        {
            ExactNoticeReload();
            return exactWait;
        }
    }

    private static void ExactNoticeReload()
    {
        if (ReferenceEquals(exactGame, Current.Game)) return;
        if (exactWait is { } lost)
        {
            lost.End(ExactWait.Reloaded, "timer", TickPatch.Timer, TickPatch.Timer);
            ExactFinish();
        }

        exactGame = Current.Game;
        exactReadiness = new ExactReadiness();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ExactCancel(int id)
    {
        RequireSynchronized("Ending a wait must be synchronized");
        ExactNoticeReload();
        exactReadiness.Cancel(id);
        exactCancelled = id;
        if (exactWait?.Id != id) return;
        exactWait = null;
        MP.AsyncWorldTime.SetTimeEverywhere(TimeSpeed.Paused);
    }

    // Runs in every game, also in one that catches up. Multiplayer only logs what a command throws, and the wait would never
    // end: so whatever goes wrong here is the wait's result.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ExactReady(string role, string text)
    {
        RequireSynchronized("Waiting must be synchronized");
        ExactNoticeReload();
        using var json = JsonDocument.Parse(text);
        var request = json.RootElement.Clone();
        var id = Int(request, "id", -1);
        if (!exactReadiness.Ready(id, role, text, out var conflict)) return;
        var timer = TickPatch.Timer;
        // Not the map of the wait before, should this one fail before it has its own.
        exactMap = -1;
        try
        {
            Require(conflict == null, conflict);
            var speed = ExactSpeed(request);
            var map = MapByName(Str(request, "map"));
            exactMap = map.uniqueID;
            var ticks = map.AsyncTime().mapTicks;
            Func<bool> condition = null;
            ExactAsk(map, () => condition = ExactConditions[Str(request, "until")](request));
            exactWait = new ExactWait(id, condition, ticks, timer, ExactWithin(request));
            ExactLook("start", ticks);
            MP.AsyncWorldTime.SetTimeEverywhere(exactWait.Reason == null ? speed : TimeSpeed.Paused);
        }
        catch (Exception e)
        {
            exactWait = new ExactWait(id, null, 0, timer, 0);
            exactWait.Fail(e.ToString(), "start", 0, timer);
            MP.AsyncWorldTime.SetTimeEverywhere(TimeSpeed.Paused);
        }

        if (exactWait.Reason != null) ExactFinish();
    }

    private static void ExactMapTicked(AsyncTimeComp __instance)
    {
        if (exactWait != null) ExactLook("map " + __instance.map.uniqueID, __instance.mapTicks);
    }

    private static void ExactWorldTicked(AsyncWorldTimeComp __instance)
    {
        if (exactWait != null) ExactLook("world", __instance.worldTicks);
    }

    // The end of a step: the world and every map have had their ticks. Inside a step the clocks that come later would lose
    // theirs, and the world would stay ahead of them.
    private static void ExactStepDone()
    {
        if (ExactOpen is not { } wait) return;
        var map = ExactMap();
        var ticks = map?.AsyncTime().mapTicks;
        ExactLook("step", ticks ?? -1);
        wait.StepDone("step", TickPatch.Timer, ticks);
        if (wait.Reason == null) return;
        MP.AsyncWorldTime.SetTimeEverywhere(TimeSpeed.Paused);
        ExactFinish();
    }

    // A loop: this runs after every tick.
    private static Map ExactMap()
    {
        foreach (var map in Find.Maps)
            if (map.uniqueID == exactMap) return map;
        return null;
    }

    private static void ExactLook(string clock, int tick)
    {
        if (exactWait.Reason != null) return;
        var map = ExactMap();
        ExactAsk(map, () => exactWait.Check(clock, tick, TickPatch.Timer, map?.AsyncTime().mapTicks));
    }

    // Outside a tick the game's clock is that of the map a player looks at, and the random numbers are the game's own.
    private static void ExactAsk(Map map, Action ask)
    {
        var before = TimeSnapshot.GetAndSetFromMap(map);
        Rand.PushState();
        try
        {
            ask();
        }
        finally
        {
            Rand.PopState();
            before?.Set();
        }
    }

    private static void ExactFinish()
    {
        var wait = exactWait;
        exactWait = null;
        var clocks = ExactClocks();
        var now = wait.Clock != null && clocks.TryGetValue(wait.Clock, out var ticks) ? ticks : wait.Tick;
        var result = new Dictionary<string, object>
        {
            ["id"] = wait.Id,
            // What must be the same in both games, and in one that replays the wait.
            ["same"] = new
            {
                reason = wait.Reason, map = exactMap, start = new { ticks = wait.StartTicks, timer = wait.StartTimer }, limit = wait.Limit,
                // A hit inside a step has the timer of that step, and the stop after it the next one. Only a hit that was first
                // seen at the end of the step has the same timer as the stop.
                hit = new { clock = wait.Clock, tick = wait.Tick, timer = wait.Timer }, late = now - wait.Tick,
                // It held already, and no time went by.
                at_start = wait.Clock == "start", stop = new { timer = TickPatch.Timer, clocks },
            },
            ["error"] = wait.Error,
            ["replayed"] = TickPatch.Simulating,
        };
        exactResults[wait.Id] = result;
        // A game that catches up answers nobody.
        Emit(TickPatch.Simulating ? "exact_replayed" : "exact_stopped", result);
    }

    // The ticks of the world and of every map.
    private static Dictionary<string, int> ExactClocks()
    {
        var clocks = new Dictionary<string, int>();
        if (MP.AsyncWorldTime == null || !GameReady) return clocks;
        clocks["world"] = MP.AsyncWorldTime.worldTicks;
        foreach (var map in Find.Maps.OrderBy(m => m.uniqueID)) clocks["map " + map.uniqueID] = map.AsyncTime().mapTicks;
        return clocks;
    }
}
