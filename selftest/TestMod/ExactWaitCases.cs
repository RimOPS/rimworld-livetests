using System;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using Verse;

namespace LiveTests;

// Conditions that go wrong on purpose, and an order whose effect a wait must find.
public static partial class Actions
{
    // How often either player gave the order. Saved with nothing: the cases only compare it within one connection.
    private static int orders;

    static partial void RegisterCasePack()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(CountOrder));
        ExactConditions["orders"] = request =>
        {
            var count = Int(request, "count", 0);
            return () => orders >= count;
        };
        // One game never sees it, as when a mod's change reaches only one of them.
        ExactConditions["ticks on one game"] = request =>
        {
            var end = Find.TickManager.TicksGame + Int(request, "count", 0);
            var sees = Environment.GetEnvironmentVariable("LIVETEST_ROLE") == Str(request, "role");
            return () => sees && Find.TickManager.TicksGame >= end;
        };
        // One game sees it later than the other, so both stop, but not together.
        ExactConditions["ticks, later on one game"] = request =>
        {
            var later = Environment.GetEnvironmentVariable("LIVETEST_ROLE") == Str(request, "role") ? Int(request, "later", 0) : 0;
            var end = Find.TickManager.TicksGame + Int(request, "count", 0) + later;
            return () => Find.TickManager.TicksGame >= end;
        };
        ExactConditions["never"] = _ => () => false;
        ExactConditions["broken"] = request =>
        {
            var end = Find.TickManager.TicksGame + Int(request, "count", 0);
            return () => Find.TickManager.TicksGame < end ? false : throw new InvalidOperationException("This condition breaks on purpose");
        };
        ExactConditions["broken at the start"] = _ => throw new InvalidOperationException("This condition never starts");
        SnapshotFields.Add(snapshot => snapshot["orders"] = orders);
    }

    /// <summary>Gives an order that both games carry out, and does not wait for it.</summary>
    [DebugAction(Category, "Live: order", allowedGameStates = AllowedGameStates.Playing)]
    public static void Order() => CountOrder();

    /// <summary>
    /// Asks the condition "until", one of <see cref="ExactConditions"/> with its own arguments, once: an action of a case pack
    /// that reads conditions.
    /// </summary>
    [DebugAction(Category, "Live: ask condition", allowedGameStates = AllowedGameStates.Playing)]
    public static void AskCondition()
    {
        var request = Request();
        var until = Str(request, "until") ?? "";
        Require(ExactConditions.ContainsKey(until), $"Unknown condition: {until}");
        Emit("condition_asked", new { until, holds = ExactConditions[until](request)() });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void CountOrder() => orders++;
}
