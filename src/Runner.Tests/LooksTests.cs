using System.Diagnostics;
using NUnit.Framework;

namespace LiveTests.Runner.Tests;

/// <summary>When a wait looks again, and that its time limit and cancelling work as before.</summary>
public class LooksTests
{
    private sealed class Probe(CancellationToken ct) : SuiteBase([], ct)
    {
        public override List<CaseResult> Cases { get; } = [];

        public override Task RunAsync() => Task.CompletedTask;

        public Task WaitUntil(Func<bool> look, int timeoutSeconds) => Until(() => Task.FromResult(look()), timeoutSeconds, "It did not happen");
    }

    [Test]
    public void AWaitLooksAgainSoonTwiceAndThenEveryHalfSecond()
    {
        var pauses = Enumerable.Range(0, 6).Select(n => (int)Looks.Pause(n).TotalMilliseconds);
        Assert.That(pauses, Is.EqualTo(new[] { 100, 200, 500, 500, 500, 500 }));
    }

    [Test]
    public async Task EachPauseIsTheNextOne()
    {
        var looks = new Looks();
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 3; i++) await looks.NextAsync(CancellationToken.None);
        // 800 ms in all; only the least is certain on a busy computer. A timer may end a little early.
        Assert.That(watch.ElapsedMilliseconds, Is.GreaterThan(700));
    }

    [Test]
    public void WhatIsTrueAtOnceIsNotWaitedFor()
    {
        Assert.That(new Probe(CancellationToken.None).WaitUntil(() => true, 60).IsCompletedSuccessfully, Is.True);
    }

    [Test]
    public async Task AWaitEndsWithTheFirstLookThatFindsIt()
    {
        var looks = 0;
        await new Probe(CancellationToken.None).WaitUntil(() => ++looks == 3, 60);
        Assert.That(looks, Is.EqualTo(3));
    }

    [Test]
    public void AWaitFailsAfterItsLimitAndNotBefore()
    {
        var watch = Stopwatch.StartNew();
        var failure = Assert.ThrowsAsync<TimeoutException>(() => new Probe(CancellationToken.None).WaitUntil(() => false, 1));
        Assert.That(failure!.Message, Is.EqualTo("It did not happen"));
        Assert.That(watch.Elapsed.TotalSeconds, Is.GreaterThanOrEqualTo(0.95));
    }

    [Test]
    public void ACancelledRunEndsTheWait()
    {
        using var run = new CancellationTokenSource();
        var looks = 0;
        Assert.That(async () => await new Probe(run.Token).WaitUntil(() =>
        {
            if (++looks == 3) run.Cancel();
            return false;
        }, 60), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(looks, Is.EqualTo(3), "It looked again after the run was cancelled");
    }
}
