// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Workers.Queues;

/// <summary>How a queue worker receives and bounds its work.</summary>
/// <param name="BatchSize">Messages received at once and processed concurrently (at most 32, the queue service's limit).</param>
/// <param name="VisibilityTimeout">How long a received message stays hidden; longer than <paramref name="MessageTimeout"/>, so a message is never delivered twice while still being processed.</param>
/// <param name="MessageTimeout">How long one message may run before it is cancelled and left for redelivery.</param>
/// <param name="MaxIdleDelay">The longest pause between receives while the queue is empty (the pause doubles from one second).</param>
/// <param name="MaxDequeueCount">Deliveries after which the queue moves a message to its poison queue, for the log line that says so.</param>
public sealed record QueueWorkerSettings(int BatchSize, TimeSpan VisibilityTimeout, TimeSpan MessageTimeout, TimeSpan MaxIdleDelay, int MaxDequeueCount)
{
    /// <summary>The settings both workers run with in production.</summary>
    public static QueueWorkerSettings Default(int maxDequeueCount) =>
        new(16, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(30), maxDequeueCount);
}
