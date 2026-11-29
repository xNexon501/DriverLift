namespace DriverLift.Engine.Tests;

public class ParallelDownloadsTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task LookupsRunOneAtATimeInOrder()
    {
        int active = 0, maxActive = 0;
        var order = new List<int>();
        var run = ParallelDownloads.Start(
            [0, 1, 2, 3, 4],
            maxParallel: 3,
            async (item, _, ct) =>
            {
                int now = Interlocked.Increment(ref active);
                lock (order)
                {
                    order.Add(item);
                    maxActive = Math.Max(maxActive, now);
                }

                await Task.Delay(10, ct);
                Interlocked.Decrement(ref active);
                return item;
            },
            (_, _, found, _) => Task.FromResult(found * 10),
            TestContext.Current.CancellationToken);

        await run.Completion.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.Equal([0, 1, 2, 3, 4], order);
        Assert.Equal(1, maxActive);
        int[] results = await Task.WhenAll(run.Items);
        Assert.Equal([0, 10, 20, 30, 40], results);
    }

    [Fact]
    public async Task DownloadsRunInParallelUpToTheLimit()
    {
        int active = 0, maxActive = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = ParallelDownloads.Start(
            [0, 1, 2, 3, 4, 5],
            maxParallel: 3,
            (item, _, _) => Task.FromResult(item),
            async (item, _, _, _) =>
            {
                int now = Interlocked.Increment(ref active);
                InterlockedMax(ref maxActive, now);
                await release.Task;
                Interlocked.Decrement(ref active);
                return item;
            },
            TestContext.Current.CancellationToken);

        // Three downloads start and hold their slots until released.
        await WaitUntil(() => Volatile.Read(ref active) == 3);
        Assert.False(run.Items[3].IsCompleted);
        release.SetResult();
        await run.Completion.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.Equal(3, maxActive);
        int[] results = await Task.WhenAll(run.Items);
        Assert.Equal([0, 1, 2, 3, 4, 5], results);
    }

    [Fact]
    public async Task FailureFaultsOnlyThatItem()
    {
        var run = ParallelDownloads.Start(
            [0, 1, 2],
            maxParallel: 2,
            (item, _, _) => item == 0 ? Task.FromException<int>(new IOException("lookup failed")) : Task.FromResult(item),
            (item, _, found, _) => item == 2 ? Task.FromException<int>(new IOException("download failed")) : Task.FromResult(found),
            TestContext.Current.CancellationToken);

        await run.Completion.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.Equal("lookup failed", (await Assert.ThrowsAsync<IOException>(() => run.Items[0])).Message);
        Assert.Equal(1, await run.Items[1]);
        Assert.Equal("download failed", (await Assert.ThrowsAsync<IOException>(() => run.Items[2])).Message);
    }

    [Fact]
    public async Task CancelEndsUnfinishedItemsAsCancelled()
    {
        using var cancel = new CancellationTokenSource();
        var run = ParallelDownloads.Start(
            [0, 1, 2, 3],
            maxParallel: 1,
            (item, _, _) => Task.FromResult(item),
            async (item, _, _, ct) =>
            {
                if (item == 0)
                {
                    return item;
                }

                await Task.Delay(Timeout.Infinite, ct);
                return item;
            },
            cancel.Token);

        Assert.Equal(0, await run.Items[0].WaitAsync(_timeout, TestContext.Current.CancellationToken));
        await cancel.CancelAsync();
        await run.Completion.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        foreach (var item in run.Items.Skip(1))
        {
            Assert.True(item.IsCanceled);
        }
    }

    [Fact]
    public async Task NoLookupWhileEverySlotIsBusy()
    {
        int lookups = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = ParallelDownloads.Start(
            [0, 1, 2],
            maxParallel: 1,
            (item, _, _) =>
            {
                Interlocked.Increment(ref lookups);
                return Task.FromResult(item);
            },
            async (item, _, _, _) =>
            {
                await release.Task;
                return item;
            },
            TestContext.Current.CancellationToken);

        // The first download holds the only slot; the next lookup waits for it, so a stop now costs no quota.
        await WaitUntil(() => Volatile.Read(ref lookups) == 1);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref lookups));

        release.SetResult();
        await run.Completion.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.Equal(3, lookups);
    }

    [Fact]
    public async Task FailedLookupFreesItsSlot()
    {
        var run = ParallelDownloads.Start(
            [0, 1, 2],
            maxParallel: 1,
            (item, _, _) => item == 1 ? Task.FromException<int>(new IOException("lookup failed")) : Task.FromResult(item),
            (_, _, found, _) => Task.FromResult(found * 10),
            TestContext.Current.CancellationToken);

        await run.Completion.WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.Equal(0, await run.Items[0]);
        await Assert.ThrowsAsync<IOException>(() => run.Items[1]);
        Assert.Equal(20, await run.Items[2]);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow + _timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "condition not reached in time");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }
}
