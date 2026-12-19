// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// An at-least-once work queue. A received message stays invisible for the visibility timeout; if it
/// is not completed in that time it is delivered again, so handlers must be idempotent. Order is not guaranteed.
/// </summary>
public interface IWorkQueue<T>
{
    /// <summary>Enqueues a message, optionally invisible until <paramref name="delay"/> has passed.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="delay"/> is negative or longer than seven days.</exception>
    Task EnqueueAsync(T message, TimeSpan? delay, CancellationToken cancellationToken);

    /// <summary>Receives up to <paramref name="maxMessages"/> messages, hiding each for <paramref name="visibilityTimeout"/>. Returns an empty list when none are visible.</summary>
    Task<IReadOnlyList<QueueMessage<T>>> ReceiveAsync(int maxMessages, TimeSpan visibilityTimeout, CancellationToken cancellationToken);

    /// <summary>Deletes a processed message. Completing an already-completed or expired receipt is not an error.</summary>
    Task CompleteAsync(QueueMessage<T> message, CancellationToken cancellationToken);
}
