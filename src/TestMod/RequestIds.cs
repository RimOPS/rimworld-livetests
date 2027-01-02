using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Verse;

namespace LiveTests;

// The runner gives every request an ID, next to the request in its file. Each event an action writes names the ID, so a
// request can tell its own event from another's of the same name: a synchronized command writes its event in every game,
// also in those that didn't ask for it.
public static partial class Actions
{
    private static string lastRequestId;

    /// <summary>
    /// The request that the action or synchronized command running now answers. Null outside of both, and for one that was
    /// started without a request.
    /// </summary>
    internal static string RequestId { get; private set; }

    // A request's file stays until the next one, and an action started without a request must not answer it again.
    // Returns whether RIMAPI goes on and runs the action; if not, its answer is the failure.
    internal static bool StartRequest(string id, MethodBase __originalMethod, ref object __result)
    {
        using var file = RequestFile();
        var request = file == null ? null : Str(file.RootElement, "id");
        RequestId = request == lastRequestId ? null : request;
        lastRequestId = request;
        if (RequestId == null || UnknownOptions(id, file.RootElement) is not { } unknown) return true;
        // RIMAPI makes this answer itself when an action throws, but catches nothing that is thrown here.
        __result = AccessTools.Method(((MethodInfo)__originalMethod).ReturnType, "Fail", [typeof(string)]).Invoke(null, [unknown]);
        return false;
    }

    // What stops the check is an error, as in ActionScanPatch: the run must not pass with options that nobody checked.
    private static readonly KnownOptions Options = new(typeof(Actions).Assembly, text => Log.Error($"[LIVE] {text}"));

    // This assembly's actions by RIMAPI's ID for them, which is their assembly and signature in Base64 for URLs. Null if
    // they can't be listed.
    private static readonly Lazy<Dictionary<string, MethodInfo>> ActionsById = new(() =>
    {
        try
        {
            return typeof(Actions).Assembly.GetTypes().SelectMany(t => t.GetMethods(AccessTools.allDeclared))
                .Where(m => m.GetCustomAttribute<DebugActionAttribute>() != null && m.GetParameters().Length == 0)
                .ToDictionary(m => Convert.ToBase64String(Encoding.UTF8.GetBytes(
                    $"{m.Module.Assembly.GetName().Name}|{m.DeclaringType.FullName}.{m.Name}()")).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        }
        catch (Exception e)
        {
            Log.Error($"[LIVE] Unknown options are not noticed, as the test mod's actions can't be listed: {e.Message}");
            return null;
        }
    });

    // What to say about options of the request that the action doesn't know; null if it knows them all.
    private static string UnknownOptions(string actionId, JsonElement file)
    {
        if (actionId == null || ActionsById.Value == null || !file.TryGetProperty("request", out var request)) return null;
        if (!ActionsById.Value.TryGetValue(actionId, out var action))
        {
            Log.ErrorOnce($"[LIVE] Unknown options are not noticed for {actionId}: RIMAPI's ID is none of a test mod's action",
                "LiveTests.UnknownOptions".GetHashCode());
            return null;
        }
        var unknown = Options.Unknown(action, request);
        return unknown.Count == 0 ? null
            : $"\"{action.GetCustomAttribute<DebugActionAttribute>().name}\" knows no option {string.Join(", ", unknown.Select(o => $"\"{o}\""))}";
    }

    internal static void EndRequest() => RequestId = null;

    private static JsonDocument RequestFile()
    {
        var path = Environment.GetEnvironmentVariable("LIVETEST_REQUEST");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        return JsonDocument.Parse(File.ReadAllText(path));
    }
}

/// <summary>
/// Sets <see cref="Actions.RequestId"/> while RIMAPI runs an action, and refuses a request with an option that the action
/// doesn't know.
/// </summary>
internal static class RequestIdPatch
{
    private const string Service = "RIMAPI.Services.DebugActionService", Run = "RunDebugAction";

    public static void Apply()
    {
        var type = AccessTools.TypeByName(Service);
        var run = type == null ? null : AccessTools.Method(type, Run);
        if (run == null)
        {
            Log.Error($"[LIVE] RIMAPI has no {Service}.{Run}, so no event names its request and every request times out. "
                + "Adapt RequestIdPatch to this RIMAPI version");
            return;
        }
        new Harmony("rwmt.live-tests.request-ids").Patch(run, prefix: new HarmonyMethod(typeof(Actions), nameof(Actions.StartRequest)),
            finalizer: new HarmonyMethod(typeof(Actions), nameof(Actions.EndRequest)));
    }
}
