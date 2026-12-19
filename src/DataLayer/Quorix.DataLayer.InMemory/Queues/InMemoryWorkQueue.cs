// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Queues;

/// <summary>
/// In-memory <see cref="IWorkQueue{T}"/> with the Azure Queue Storage semantics: a received message
/// is hidden for the visibility timeout and delivered again if not completed, each receive gets a new
/// receipt, and a message received more than <see cref="MaxDequeueCount"/> times moves to
/// <see cref="Poisoned"/> instead of being delivered. Time comes from the <see cref="TimeProvider"/>.
/// </summary>
public class InMemoryWorkQueue<T>(TimeProvider timeProvider, int maxDequeueCount = InMemoryWorkQueue<T>.DefaultMaxDequeueCount) : IWorkQueue<T>
{
    /// <summary>Deliveries after which a message is poisoned.</summary>
    public const int DefaultMaxDequeueCount = 5;

    private readonly TimeProvider _time = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly Lock _gate = new();
    private readonly List<Entry> _messages = [];
    private readonly List<T> _poisoned = [];

    /// <summary>Deliveries after which a message is poisoned.</summary>
    public int MaxDequeueCount { get; } = maxDequeueCount > 0 ? maxDequeueCount : throw new ArgumentOutOfRangeException(nameof(maxDequeueCount));

    /// <summary>Messages taken out of the queue after too many deliveries, oldest first.</summary>
    public IReadOnlyList<T> Poisoned
    {
        get
        {
            lock (_gate)
            {
                return [.. _poisoned];
            }
        }
    }

    /// <summary>The longest delay accepted, matching Azure Queue Storage's longest visibility timeout.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromDays(7);

    public Task EnqueueAsync(T message, TimeSpan? delay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delay), delay, "A delay cannot be negative.");
        }

        if (delay > MaxDelay)
        {
            throw new ArgumentOutOfRangeException(nameof(delay), delay, "A delay cannot exceed seven days, the queue service's longest visibility timeout.");
        }

        lock (_gate)
        {
            _messages.Add(new Entry(message) { VisibleAt = _time.GetUtcNow() + (delay ?? TimeSpan.Zero) });
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<QueueMessage<T>>> ReceiveAsync(int maxMessages, TimeSpan visibilityTimeout, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMessages, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(visibilityTimeout, TimeSpan.Zero);
        DateTimeOffset now = _time.GetUtcNow();
        List<QueueMessage<T>> received = [];
        lock (_gate)
        {
            foreach (Entry entry in _messages.Where(m => m.VisibleAt <= now).ToList())
            {
                if (received.Count == maxMessages)
                {
                    break;
                }

                entry.DequeueCount++;
                if (entry.DequeueCount > MaxDequeueCount)
                {
                    _messages.Remove(entry);
                    _poisoned.Add(entry.Body);
                    continue;
                }

                entry.Receipt = Guid.NewGuid().ToString("N");
                entry.VisibleAt = now + visibilityTimeout;
                received.Add(new QueueMessage<T>(entry.Body, entry.Receipt, entry.DequeueCount));
            }
        }

        return Task.FromResult<IReadOnlyList<QueueMessage<T>>>(received);
    }

    public Task CompleteAsync(QueueMessage<T> message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            _messages.RemoveAll(m => m.Receipt == message.Receipt);
        }

        return Task.CompletedTask;
    }

    private sealed class Entry(T body)
    {
        public T Body { get; } = body;

        public DateTimeOffset VisibleAt { get; set; }

        public int DequeueCount { get; set; }

        public string? Receipt { get; set; }
    }
}
