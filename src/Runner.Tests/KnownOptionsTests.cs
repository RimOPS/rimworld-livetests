using System.Text.Json;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>Each test asks for an option that the action knows in one way, and for "witin", which no code here names.</summary>
public class KnownOptionsTests
{
    private static readonly List<string> Warnings = [];
    private static readonly KnownOptions Options = new(typeof(KnownOptionsTests).Assembly, Warnings.Add);

    private static string? Str(JsonElement request, string name) => request.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static List<string> Unknown(Action action, string request) =>
        Options.Unknown(action.Method, JsonDocument.Parse(request).RootElement);

    private static JsonElement Request() => default;

    private static void Plain()
    {
        var request = Request();
        if (Str(request, "until") == "ticks") Str(request, "within");
        if (request.TryGetProperty("direct", out _)) Helper(request);
    }

    private static void Helper(JsonElement request) => Str(request, "in a helper");

    [Test]
    public void AnOptionThatTheActionsCodeDoesNotNameIsUnknown()
    {
        Assert.That(Unknown(Plain, """{"until": "ticks", "witin": 5, "clock": "map"}"""), Is.EqualTo(new[] { "witin", "clock" }));
    }

    [Test]
    public void AnOptionThatIsReadOnlyInSomeSituationsIsKnown()
    {
        Assert.That(Unknown(Plain, """{"until": "gone", "within": 5, "direct": 1, "in a helper": 2}"""), Is.Empty);
    }

    [Test]
    public void ARequestWithoutOptionsHasNoUnknownOnes()
    {
        Assert.That(Unknown(Plain, "{}"), Is.Empty);
        Assert.That(Unknown(Plain, "null"), Is.Empty);
    }

    [Test]
    public void AnotherActionsOptionIsUnknown()
    {
        Assert.That(Unknown(Later, """{"within": 5}"""), Is.EqualTo(new[] { "within" }));
    }

    private static Func<bool>? later;
    private static readonly Queue<(JsonElement Request, string Id)> Waiting = new();

    private static void Later()
    {
        var request = Request();
        later = () => Str(request, "in a closure") == "";
    }

    private static void Queued() => Waiting.Enqueue((Request(), ""));

    // As a patch of the game's drawing does.
    private static void Drain() => Str(Waiting.Dequeue().Request, "in the queue");

    private static JsonElement Kept { get; set; }

    private static void Keep() => Kept = Request();

    private static void AskKept() => Str(Kept, "in the property");

    private static string? waitsFor;

    private static void Wait() => waitsFor = "";

    private static void OnceReached()
    {
        if (waitsFor != null) Str(Request(), "after the wait");
    }

    [TestCase(nameof(Later), "in a closure")]
    [TestCase(nameof(Queued), "in the queue")]
    [TestCase(nameof(Keep), "in the property")]
    [TestCase(nameof(Wait), "after the wait")]
    [TestCase(nameof(Iterate), "in an iterator")]
    [TestCase(nameof(RunAsync), "in an async method")]
    [TestCase(nameof(Make), "in an object")]
    public void AnOptionThatIsReadLaterIsKnown(string action, string option)
    {
        var method = typeof(KnownOptionsTests).GetMethod(action, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var request = JsonDocument.Parse($$"""{"{{option}}": 1, "witin": 5}""").RootElement;
        Assert.That(Options.Unknown(method, request), Is.EqualTo(new[] { "witin" }));
    }

    private static IEnumerable<string?> Iterate()
    {
        yield return Str(Request(), "in an iterator");
    }

    private static async Task RunAsync()
    {
        await Task.Yield();
        Str(Request(), "in an async method");
    }

    private sealed class Reader
    {
        public string? Read(JsonElement request) => Str(request, "in an object");
    }

    private static object Make() => new Reader();

    private static readonly Dictionary<string, Func<JsonElement, Func<bool>>> Conditions = new()
    {
        ["door open"] = request => () => Str(request, "door") == "",
        ["orders"] = request => () => Str(request, "orders sent") == "",
    };

    private static void RunUntil() => Conditions[Str(Request(), "until")!](Request());

    private static void Report()
    {
        foreach (var group in Conditions) Request().TryGetProperty(group.Key, out _);
    }

    [Test]
    public void OnlyTheConditionThatTheRequestNamesAddsItsOptions()
    {
        Assert.That(Unknown(RunUntil, """{"until": "door open", "door": "a"}"""), Is.Empty);
        Assert.That(Unknown(RunUntil, """{"until": "door open", "orders sent": 1, "witin": 5}"""), Is.EqualTo(new[] { "orders sent", "witin" }));
    }

    private static readonly List<Action<JsonElement>> Parts = [request => Str(request, "in a list")];

    private static void EachPart() => Parts.ForEach(p => p(Request()));

    [Test]
    public void EveryPartOfAListAddsItsOptions()
    {
        Assert.That(Unknown(EachPart, """{"in a list": 1, "witin": 5}"""), Is.EqualTo(new[] { "witin" }));
    }

    private static void AskEach<T>(T[] names) => Array.ForEach(names, n => Str(Request(), "in a generic method" + n));

    private static void Generic() => AskEach([1]);

    [Test]
    public void AGenericMethodIsRead()
    {
        Assert.That(Unknown(Generic, """{"in a generic method": 1, "witin": 5}"""), Is.EqualTo(new[] { "witin" }));
    }

    [Test]
    public void AllCodeCanBeRead()
    {
        Unknown(Plain, """{"witin": 5}""");
        Assert.That(Warnings, Is.Empty);
    }

    [Test]
    public void AGroupIsKnownByItsName()
    {
        Assert.That(Unknown(Report, """{"orders": [], "witin": 5}"""), Is.EqualTo(new[] { "witin" }));
    }
}
