namespace MilkiBotFramework.Platforms.QQ.Connecting;

internal readonly record struct QScheduledMediaImageDelete(string ImageId, int Attempt);

/// <summary>
/// 维护待销毁的 QQ <c>/v2/media-images</c> 图片素材队列（按目标销毁时间排序）。
/// 独立于 <see cref="QApi"/> 注册以避免循环依赖。
/// </summary>
public sealed class QMediaImageCleanupQueue
{
    private readonly TimeProvider _timeProvider;
    private readonly object _lock = new();
    private readonly Dictionary<string, ScheduledEntry> _entries = new(StringComparer.Ordinal);
    private readonly PriorityQueue<QueueItem, DateTimeOffset> _heap = new();
    private TaskCompletionSource _wakeup = CreateWakeupSource();

    public QMediaImageCleanupQueue() : this(TimeProvider.System)
    {
    }

    internal QMediaImageCleanupQueue(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    internal TimeProvider TimeProvider => _timeProvider;

    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public bool IsScheduled(string imageId)
    {
        if (string.IsNullOrWhiteSpace(imageId))
        {
            return false;
        }

        lock (_lock)
        {
            return _entries.ContainsKey(imageId);
        }
    }

    public void ScheduleDelete(string imageId, TimeSpan delay, int attempt = 0)
    {
        if (string.IsNullOrWhiteSpace(imageId))
        {
            return;
        }

        var clampedDelay = delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
        var deleteAt = _timeProvider.GetUtcNow() + clampedDelay;

        lock (_lock)
        {
            if (_entries.TryGetValue(imageId, out var existing))
            {
                if (deleteAt <= existing.DeleteAt && attempt <= existing.Attempt)
                {
                    return;
                }

                var effectiveDeleteAt = deleteAt > existing.DeleteAt ? deleteAt : existing.DeleteAt;
                var effectiveAttempt = Math.Max(attempt, existing.Attempt);
                var version = existing.Version + 1;
                _entries[imageId] = new ScheduledEntry(effectiveDeleteAt, effectiveAttempt, version);
                _heap.Enqueue(new QueueItem(imageId, effectiveDeleteAt, effectiveAttempt, version), effectiveDeleteAt);
            }
            else
            {
                const long version = 1;
                _entries[imageId] = new ScheduledEntry(deleteAt, attempt, version);
                _heap.Enqueue(new QueueItem(imageId, deleteAt, attempt, version), deleteAt);
            }

            SignalWakeupLocked();
        }
    }

    public bool TryCancel(string imageId)
    {
        if (string.IsNullOrWhiteSpace(imageId))
        {
            return false;
        }

        lock (_lock)
        {
            if (!_entries.Remove(imageId))
            {
                return false;
            }

            SignalWakeupLocked();
            return true;
        }
    }

    internal async Task<QScheduledMediaImageDelete> WaitNextDueAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TimeSpan? waitDelay = null;
            Task wakeupTask;
            lock (_lock)
            {
                PruneStaleHeadsLocked();
                if (_heap.TryPeek(out var head, out _))
                {
                    var now = _timeProvider.GetUtcNow();
                    if (head.DeleteAt <= now)
                    {
                        _heap.Dequeue();
                        _entries.Remove(head.ImageId);
                        return new QScheduledMediaImageDelete(head.ImageId, head.Attempt);
                    }

                    waitDelay = head.DeleteAt - now;
                }

                wakeupTask = _wakeup.Task;
            }

            if (waitDelay.HasValue)
            {
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var delayTask = Task.Delay(waitDelay.Value, _timeProvider, delayCts.Token);
                var completed = await Task.WhenAny(delayTask, wakeupTask).ConfigureAwait(false);
                if (completed == wakeupTask)
                {
                    await delayCts.CancelAsync().ConfigureAwait(false);
                    try
                    {
                        await delayTask.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected when a wakeup interrupts the scheduled delay.
                    }
                }
                else
                {
                    await delayTask.ConfigureAwait(false);
                }
            }
            else
            {
                await wakeupTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void PruneStaleHeadsLocked()
    {
        while (_heap.TryPeek(out var head, out _))
        {
            if (_entries.TryGetValue(head.ImageId, out var current) && current.Version == head.Version)
            {
                break;
            }

            _heap.Dequeue();
        }
    }

    private void SignalWakeupLocked()
    {
        var previous = _wakeup;
        _wakeup = CreateWakeupSource();
        previous.TrySetResult();
    }

    private static TaskCompletionSource CreateWakeupSource()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly record struct ScheduledEntry(DateTimeOffset DeleteAt, int Attempt, long Version);
    private readonly record struct QueueItem(string ImageId, DateTimeOffset DeleteAt, int Attempt, long Version);
}
