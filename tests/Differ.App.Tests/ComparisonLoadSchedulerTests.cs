using System.Collections.Concurrent;
using Differ.App.Services;

namespace Differ.App.Tests;

public sealed class ComparisonLoadSchedulerTests
{
    [Fact]
    public async Task RunAsyncUsesAtMostTwoWorkersAndPrioritizesSelectedTab()
    {
        using var scheduler = new ComparisonLoadScheduler();
        var firstStarted = NewSignal();
        var secondStarted = NewSignal();
        var releaseFirst = NewSignal();
        var releaseSecond = NewSignal();
        var startOrder = new ConcurrentQueue<string>();

        var first = scheduler.RunAsync(
            () => false,
            async cancellationToken =>
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.WaitAsync(cancellationToken);
                return 1;
            },
            CancellationToken.None);
        var second = scheduler.RunAsync(
            () => false,
            async cancellationToken =>
            {
                secondStarted.TrySetResult();
                await releaseSecond.Task.WaitAsync(cancellationToken);
                return 2;
            },
            CancellationToken.None);
        await Task.WhenAll(firstStarted.Task, secondStarted.Task)
            .WaitAsync(TimeSpan.FromSeconds(2));

        var background = scheduler.RunAsync(
            () => false,
            _ =>
            {
                startOrder.Enqueue("background");
                return Task.FromResult(3);
            },
            CancellationToken.None);
        var selected = scheduler.RunAsync(
            () => true,
            _ =>
            {
                startOrder.Enqueue("selected");
                return Task.FromResult(4);
            },
            CancellationToken.None);

        Assert.False(background.IsCompleted);
        Assert.False(selected.IsCompleted);
        releaseFirst.TrySetResult();
        await selected.WaitAsync(TimeSpan.FromSeconds(2));
        await background.WaitAsync(TimeSpan.FromSeconds(2));
        releaseSecond.TrySetResult();
        await Task.WhenAll(first, second);

        Assert.Equal("selected", startOrder.TryDequeue(out var item) ? item : null);
    }

    [Fact]
    public async Task CancelingQueuedItemCompletesWithoutRunningOperation()
    {
        using var scheduler = new ComparisonLoadScheduler();
        var blockersStarted = 0;
        var bothStarted = NewSignal();
        var release = NewSignal();

        Task<int> StartBlocker()
        {
            return scheduler.RunAsync(
                () => false,
                async cancellationToken =>
                {
                    if (Interlocked.Increment(ref blockersStarted) == 2)
                    {
                        bothStarted.TrySetResult();
                    }

                    await release.Task.WaitAsync(cancellationToken);
                    return 1;
                },
                CancellationToken.None);
        }

        var first = StartBlocker();
        var second = StartBlocker();
        await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        using var cancellation = new CancellationTokenSource();
        var operationStarted = false;
        var queued = scheduler.RunAsync(
            () => true,
            _ =>
            {
                operationStarted = true;
                return Task.FromResult(2);
            },
            cancellation.Token);

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await queued.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(operationStarted);

        release.TrySetResult();
        await Task.WhenAll(first, second);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbandonedQueueReleasesAllLinkedTokens(bool shutDown)
    {
        using var scheduler = new ComparisonLoadScheduler();
        var started = NewSignal();
        var release = NewSignal();
        var active = 0;
        Task<int> BlockWorker() => scheduler.RunAsync(() => false, async token =>
        {
            if (Interlocked.Increment(ref active) == 2) started.TrySetResult();
            await release.Task.WaitAsync(token);
            return 1;
        }, CancellationToken.None);
        var workers = Task.WhenAll(BlockWorker(), BlockWorker());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cancellation = new CancellationTokenSource();
        var queued = Enumerable.Range(0, 128).Select(_ =>
            scheduler.RunAsync(() => false, _ => Task.FromResult(0), cancellation.Token)).ToArray();
        if (shutDown)
        {
            scheduler.Dispose();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workers.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        else
        {
            cancellation.Cancel();
            var drained = scheduler.RunAsync(() => true, _ => Task.FromResult(2), CancellationToken.None);
            release.TrySetResult();
            await Task.WhenAll(workers, drained).WaitAsync(TimeSpan.FromSeconds(5));
        }

        foreach (var task in queued)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            // A canceled task alone says nothing about the link still rooted
            // in the scheduler. WaitHandle must reject a disposed source.
            Assert.True(error.CancellationToken.IsCancellationRequested);
            Assert.Throws<ObjectDisposedException>(() => error.CancellationToken.WaitHandle);
        }
    }

    [Fact]
    public async Task ConcurrentScheduleAndShutdownNeverStrandsAcceptedWork()
    {
        using var scheduler = new ComparisonLoadScheduler();
        var start = NewSignal();
        var submissions = Enumerable.Range(0, 64).Select(async _ =>
        {
            await start.Task;
            Task<int> task;
            try
            {
                task = scheduler.RunAsync(() => false, async token =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    return 1;
                }, CancellationToken.None);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        }).ToArray();
        start.SetResult();
        scheduler.Dispose();
        await Task.WhenAll(submissions).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Throws<ObjectDisposedException>(() =>
        {
            _ = scheduler.RunAsync(() => false, _ => Task.FromResult(1), CancellationToken.None);
        });
    }

    private static TaskCompletionSource NewSignal()
    {
        return new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
