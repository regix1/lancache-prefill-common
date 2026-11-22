namespace LancachePrefill.Common.Tests;

public sealed class RequestBudgetTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(16)]
    public async Task Grants_OneTurnPerReadyRunBeforeRepeating(int runCount)
    {
        using var budget = new RequestBudget(1);
        var held = await budget.AcquireAsync("held", 1);
        var first = Enumerable.Range(0, runCount).Select(index => budget.AcquireAsync($"run{index}", 1)).ToArray();
        var second = Enumerable.Range(0, runCount).Select(index => budget.AcquireAsync($"run{index}", 1)).ToArray();
        held.Dispose();
        for (var index = 0; index < runCount; index++)
        {
            var lease = await first[index].WaitAsync(TimeSpan.FromSeconds(5));
            Assert.All(second, task => Assert.False(task.IsCompleted));
            Assert.Equal(1, budget.ActiveRequests);
            lease.Dispose();
            lease.Dispose();
        }
        for (var index = 0; index < runCount; index++)
        {
            (await second[index].WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        }
        Assert.Equal(0, budget.ActiveRequests);
    }

    [Fact]
    public async Task PerRunCeiling_DoesNotBlockEligibleSiblings()
    {
        using var budget = new RequestBudget(3);
        using var a = await budget.AcquireAsync("a", 1);
        var waitingA = budget.AcquireAsync("a", 1);
        using var b = await budget.AcquireAsync("b", 2);
        using var c = await budget.AcquireAsync("c", 3);
        Assert.False(waitingA.IsCompleted);
        Assert.Equal(3, budget.ActiveRequests);
        a.Dispose();
        using var next = await waitingA;
        Assert.Equal(3, budget.ActiveRequests);
    }

    [Fact]
    public async Task Cancellation_RemovesQueuedTurnAndDisposalFailsPendingWaiters()
    {
        using var budget = new RequestBudget(1);
        var held = await budget.AcquireAsync("held", 1);
        using var cancellation = new CancellationTokenSource();
        var canceled = budget.AcquireAsync("a", 1, cancellation.Token);
        var sibling = budget.AcquireAsync("b", 1);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        held.Dispose();
        using var granted = await sibling;
        var pending = budget.AcquireAsync("c", 1);
        budget.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => pending);
        granted.Dispose();
        Assert.Equal(0, budget.ActiveRequests);
    }

    [Fact]
    public async Task LoweredLimit_GrantsOnlyUpToTheNewLimitAsActiveRequestsFinish()
    {
        using var budget = new RequestBudget(16);
        var held = new List<IDisposable>();
        for (var index = 0; index < 8; index++) { held.Add(await budget.AcquireAsync("run", 8)); }
        var waiting = Enumerable.Range(0, 8).Select(_ => budget.AcquireAsync("run", 8)).ToArray();
        budget.ChangeLimit("run", 2);
        Assert.Equal(8, budget.ActiveRequests);
        foreach (var lease in held) { lease.Dispose(); }
        Assert.Equal(2, budget.ActiveRequests);
        // Grants go to waiters in arrival order, and a granted waiter's task finishes on the thread pool.
        await Task.WhenAll(waiting[0], waiting[1]).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, waiting.Count(task => task.IsCompleted));
    }

    [Fact]
    public async Task RaisedLimit_GrantsWaitersAtOnce()
    {
        using var budget = new RequestBudget(16);
        using var first = await budget.AcquireAsync("run", 2);
        using var second = await budget.AcquireAsync("run", 2);
        var waiting = Enumerable.Range(0, 6).Select(_ => budget.AcquireAsync("run", 2)).ToArray();
        Assert.All(waiting, task => Assert.False(task.IsCompleted));
        budget.ChangeLimit("run", 8);
        var granted = await Task.WhenAll(waiting).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(8, budget.ActiveRequests);
        foreach (var lease in granted) { lease.Dispose(); }
    }

    [Fact]
    public async Task AcquireWithTheStartValue_AfterAChange_DoesNotThrow()
    {
        using var budget = new RequestBudget(16);
        using var held = await budget.AcquireAsync("run", 8);
        budget.ChangeLimit("run", 2);
        using var next = await budget.AcquireAsync("run", 8).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, budget.LimitFor("run"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => budget.AcquireAsync("run", 4));
    }

    [Fact]
    public async Task EndRun_DropsAStoredLimitSoTheStartValueApplies()
    {
        using var budget = new RequestBudget(16);
        var held = await budget.AcquireAsync("run", 8);
        budget.ChangeLimit("run", 2);
        held.Dispose();
        budget.EndRun("run");
        using var next = await budget.AcquireAsync("run", 8);
        Assert.Equal(8, budget.LimitFor("run"));
    }

    [Fact]
    public async Task ReleaseAfterEndRun_StoresNoLimit()
    {
        using var budget = new RequestBudget(16);
        var late = await budget.AcquireAsync("run", 8);
        budget.ChangeLimit("run", 2);
        budget.EndRun("run");
        late.Dispose();
        Assert.Equal(16, budget.LimitFor("run"));
    }

    [Fact]
    public async Task LimitFor_AnswersTheLiveStoredOrProcessLimit()
    {
        using var budget = new RequestBudget(16);
        var held = await budget.AcquireAsync("run", 8);
        budget.ChangeLimit("run", 3);
        Assert.Equal(3, budget.LimitFor("run"));
        held.Dispose();
        Assert.Equal(3, budget.LimitFor("run"));
        budget.ChangeLimit("idle", 5);
        Assert.Equal(5, budget.LimitFor("idle"));
        Assert.Equal(16, budget.LimitFor("unknown"));
    }

    [Fact]
    public async Task ChangedLimit_SurvivesTheRunGoingIdleBetweenRequests()
    {
        using var budget = new RequestBudget(16);
        var held = await budget.AcquireAsync("run", 8);
        budget.ChangeLimit("run", 2);
        held.Dispose();
        using var first = await budget.AcquireAsync("run", 8);
        using var second = await budget.AcquireAsync("run", 8);
        var third = budget.AcquireAsync("run", 8);
        Assert.Equal(2, budget.LimitFor("run"));
        Assert.False(third.IsCompleted);
        first.Dispose();
        (await third.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
    }
}
