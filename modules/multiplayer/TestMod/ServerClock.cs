using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Common;
using Verse;

namespace LiveTests;

// The runner's --fast-clock: the server of the game that hosts hands out more steps per second, in every speed. What
// happens in a step stays the same.
public static partial class Actions
{
    private const int OrdinarySteps = 60;

    // How often the server goes round per second, each time with up to "ordinary steps / rounds" steps.
    private const int ServerRounds = 30;

    // What this game's server really hands out, at most: the faster clock only counts once both patches are in.
    private static int serverSteps = OrdinarySteps;

    // Why the clock that the runner asked for isn't there; null when it is.
    private static string clockRefusal;
    private static int askedSteps;

    private static void RegisterServerClock()
    {
        var asked = Environment.GetEnvironmentVariable("LIVETEST_SERVER_STEPS");
        if (string.IsNullOrEmpty(asked)) return;
        try
        {
            Require(int.TryParse(asked, out askedSteps) && askedSteps > OrdinarySteps && askedSteps % ServerRounds == 0,
                $"LIVETEST_SERVER_STEPS is a multiple of {ServerRounds} above {OrdinarySteps}, not {asked}");
            var harmony = new Harmony("rwmt.live-tests.server-clock");
            harmony.Patch(ServerMethod("TickNet"), transpiler: new HarmonyMethod(typeof(Actions), nameof(ShorterStep)));
            harmony.Patch(ServerMethod("Run"), transpiler: new HarmonyMethod(typeof(Actions), nameof(MoreStepsPerRound)));
            serverSteps = askedSteps;
        }
        catch (Exception e)
        {
            // Harmony wraps what a transpiler throws.
            clockRefusal = "The faster clock (--fast-clock) does not fit this Multiplayer version, adapt ServerClock or run without it: "
                + e.GetBaseException().Message;
            Log.Error("[LIVE] " + clockRefusal);
        }
    }

    private static MethodInfo ServerMethod(string name)
    {
        var method = AccessTools.DeclaredMethod(typeof(MultiplayerServer), name);
        Require(method != null, $"MultiplayerServer has no method {name}");
        return method;
    }

    // "if (time < least) time = least": the least time of a step is a constant in both places. The upper limit is another one.
    private static IEnumerable<CodeInstruction> ShorterStep(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var least = Enumerable.Range(0, code.Count - 1)
            .Where(i => code[i].opcode == OpCodes.Ldc_R4 && Math.Abs((float)code[i].operand - 1000f / OrdinarySteps) < 0.001f).ToList();
        Require(least.Count == 2 && code[least[1] + 1].opcode == OpCodes.Stfld && code[least[0] + 1].opcode != OpCodes.Stfld,
            $"TickNet doesn't compare and set the least time of a step once each (found {least.Count} places)");
        foreach (var i in least) code[i].operand = 1000f / askedSteps;
        return code;
    }

    // "while (... && ticked < 2)"
    private static IEnumerable<CodeInstruction> MoreStepsPerRound(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var limit = Enumerable.Range(0, code.Count - 1).Where(i => code[i].opcode == OpCodes.Ldc_I4_2
            && (code[i + 1].opcode == OpCodes.Blt || code[i + 1].opcode == OpCodes.Blt_S || code[i + 1].opcode == OpCodes.Clt)).ToList();
        Require(limit.Count == 1, $"Run doesn't limit the steps of a round in one place (found {limit.Count})");
        (code[limit[0]].opcode, code[limit[0]].operand) = (OpCodes.Ldc_I4, askedSteps / ServerRounds);
        return code;
    }
}
