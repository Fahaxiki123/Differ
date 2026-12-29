using System.Collections.Concurrent;
using Differ.Core.External;
using Microsoft.Extensions.Logging;

namespace Differ.App.Services;

/// <summary>
/// Reclaims only session-store-owned snapshots. Office readers may retain a
/// handle briefly after cancellation, so failed deletion has bounded retries.
/// </summary>
internal sealed class SnapshotCleanupService : IDisposable
{
    private static readonly TimeSpan[] DefaultRetryDelays =
    [
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(250),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(1)
    ];
    private static readonly Action<ILogger, Exception?> LogDeferredDeletion = LoggerMessage.Define(
        LogLevel.Warning,
        new EventId(2102, nameof(LogDeferredDeletion)),
        "Snapshot cleanup will be retried on exit or by expiry cleanup");
    private readonly ExternalDiffSessionStore _store;
    private readonly ILogger<SnapshotCleanupService> _logger;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;
    private readonly ConcurrentDictionary<Guid, PendingCleanup> _pending = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _gate = new();
    private bool _disposed;

    public SnapshotCleanupService(
        ExternalDiffSessionStore store,
        ILogger<SnapshotCleanupService> logger)
        : this(store, logger, DefaultRetryDelays)
    {
    }

    internal SnapshotCleanupService(
        ExternalDiffSessionStore store,
        ILogger<SnapshotCleanupService> logger,
        IReadOnlyList<TimeSpan> retryDelays)
    {
        _store = store;
        _logger = logger;
        _retryDelays = retryDelays;
    }

    public void DeleteOrQueue(ExternalDiffSession session)
    {
        if (_store.TryDelete(session))
        {
            return;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var pending = new PendingCleanup(session);
            if (_pending.TryAdd(session.SessionId, pending))
            {
                var token = _shutdown.Token;
                pending.Work = Task.Run(() => RetryAsync(pending, token));
            }
        }
    }

    internal Task WaitForRetriesAsync()
    {
        return Task.WhenAll(_pending.Values.Select(pending => pending.Work));
    }

    public void Dispose()
    {
        Task[] work;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _shutdown.Cancel();
            work = _pending.Values.Select(pending => pending.Work).ToArray();
        }

        // Dispose can itself occupy the last pool worker. Only start a dedicated
        // drain when necessary, and do not wait for queued retries before deleting.
        if (work.Length > 0)
        {
            Task.Factory.StartNew(() => DrainOnExit(work), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default).Wait(TimeSpan.FromSeconds(1));
        }
        _shutdown.Dispose();
    }

    private void DrainOnExit(Task[] work)
    {
        for (var attempt = 0; attempt < 4 && !_pending.IsEmpty; attempt++)
        {
            foreach (var pair in _pending)
            {
                TryRetire(pair.Value, CancellationToken.None);
            }

            // Only this dedicated worker waits for readers to close. A pool
            // continuation would reintroduce the same starvation on each delay.
            if (!_pending.IsEmpty && attempt < 3) Thread.Sleep(100);
        }

        Task.WaitAll(work);
    }

    private bool TryRetire(PendingCleanup pending, CancellationToken cancellationToken)
    {
        // A retry already inside the file system can overlap shutdown. Serialize
        // deletion per session without holding the queue lock during file I/O.
        lock (pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_store.TryDelete(pending.Session)) return false;
            _pending.TryRemove(pending.Session.SessionId, out _);
            return true;
        }
    }

    private async Task RetryAsync(PendingCleanup pending, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var delay in _retryDelays)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                if (TryRetire(pending, cancellationToken)) return;
            }

            LogDeferredDeletion(_logger, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The exit drain owns any remaining snapshots.
        }
    }

    private sealed class PendingCleanup(ExternalDiffSession session)
    {
        public ExternalDiffSession Session { get; } = session;

        public Task Work { get; set; } = Task.CompletedTask;
    }
}
