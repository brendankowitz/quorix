// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Storage.Queues;
using Quorix.Domain.Storage;
using AzureQueueMessage = Azure.Storage.Queues.Models.QueueMessage;

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>
/// <see cref="IWorkQueue{T}"/> over Azure Queue Storage. Messages never expire. A message delivered more
/// than <see cref="MaxDequeueCount"/> times is moved to the poison queue (<c>{name}-poison</c>) instead
/// of being returned. The receipt is the message ID and pop receipt; completing a stale receipt (the
/// message was delivered again or already deleted) is a no-op, as the contract requires.
/// </summary>
public class AzureWorkQueue<T> : IWorkQueue<T>
{
    /// <summary>Azure Queue Storage returns at most 32 messages per receive.</summary>
    public const int MaxMessagesPerReceive = 32;

    /// <summary>The longest delay (initial visibility timeout) Queue Storage accepts.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromDays(7);

    private static readonly TimeSpan NeverExpires = TimeSpan.FromSeconds(-1);

    private readonly QueueClient _queue;
    private readonly QueueClient _poison;
    private readonly IQueueMessageCodec<T> _codec;

    public AzureWorkQueue(QueueClient queue, QueueClient poison, IQueueMessageCodec<T> codec, int maxDequeueCount)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(poison);
        ArgumentNullException.ThrowIfNull(codec);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDequeueCount, 1);
        _queue = queue;
        _poison = poison;
        _codec = codec;
        MaxDequeueCount = maxDequeueCount;
    }

    /// <summary>Deliveries after which a message is poisoned.</summary>
    public int MaxDequeueCount { get; }

    /// <summary>Creates the queue and its poison queue if they do not exist.</summary>
    public async Task CreateIfNotExistsAsync(CancellationToken cancellationToken)
    {
        await _queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        await _poison.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
    }

    public async Task EnqueueAsync(T message, TimeSpan? delay, CancellationToken cancellationToken)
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

        await _queue.SendMessageAsync(_codec.Encode(message), delay, NeverExpires, cancellationToken);
    }

    public async Task<IReadOnlyList<QueueMessage<T>>> ReceiveAsync(int maxMessages, TimeSpan visibilityTimeout, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMessages, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(visibilityTimeout, TimeSpan.Zero);
        Response<AzureQueueMessage[]> response = await _queue.ReceiveMessagesAsync(
            Math.Min(maxMessages, MaxMessagesPerReceive),
            visibilityTimeout,
            cancellationToken);

        List<QueueMessage<T>> received = [];
        foreach (AzureQueueMessage message in response.Value)
        {
            if (message.DequeueCount > MaxDequeueCount)
            {
                await TryMoveToPoisonAsync(message, PoisonReason.DequeueLimit, cancellationToken);
                continue;
            }

            T body;
            try
            {
                body = _codec.Decode(message.MessageText);
            }
            catch (InvalidDataException)
            {
                // A message no codec can read will never succeed: poison it now rather than after every retry,
                // and keep the rest of the batch.
                await TryMoveToPoisonAsync(message, PoisonReason.Undecodable, cancellationToken);
                continue;
            }

            received.Add(new QueueMessage<T>(body, $"{message.MessageId}\n{message.PopReceipt}", checked((int)message.DequeueCount)));
        }

        return received;
    }

    public async Task CompleteAsync(QueueMessage<T> message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        string[] parts = message.Receipt.Split('\n');
        if (parts.Length != 2)
        {
            throw new ArgumentException("The receipt is not one this queue returned.", nameof(message));
        }

        await DeleteAsync(parts[0], parts[1], cancellationToken);
    }

    private const string PopReceiptMismatch = "PopReceiptMismatch";

    private enum PoisonReason
    {
        DequeueLimit,
        Undecodable,
    }

    /// <summary>
    /// Copies the message to the poison queue, then deletes it here. A failed move is counted on
    /// <see cref="QueueMetrics.PoisonMoveFailures"/> and leaves the message where it is: it becomes visible
    /// again after its visibility timeout and the move is retried then, so one failure never costs the
    /// rest of the batch. Cancellation is not caught.
    /// <para>
    /// The move is send-then-delete, not atomic: when the send succeeds and the delete fails, the message
    /// stays here, is moved again later, and the poison queue holds it twice. Poison handling (inspection,
    /// replay) must therefore tolerate duplicates.
    /// </para>
    /// </summary>
    private async Task TryMoveToPoisonAsync(AzureQueueMessage message, PoisonReason reason, CancellationToken cancellationToken)
    {
        KeyValuePair<string, object?> queueTag = new("queue", _queue.Name);
        KeyValuePair<string, object?> reasonTag = new("reason", reason == PoisonReason.Undecodable ? "undecodable" : "dequeue_limit");
        try
        {
            await _poison.SendMessageAsync(message.MessageText, null, NeverExpires, cancellationToken);
            await DeleteAsync(message.MessageId, message.PopReceipt, cancellationToken);
            QueueMetrics.Poisoned.Add(1, queueTag, reasonTag);
        }
        catch (RequestFailedException exception)
        {
            QueueMetrics.PoisonMoveFailures.Add(1, queueTag, reasonTag, new("status", exception.Status));
        }
    }

    private async Task DeleteAsync(string messageId, string popReceipt, CancellationToken cancellationToken)
    {
        try
        {
            await _queue.DeleteMessageAsync(messageId, popReceipt, cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == 404 || exception.ErrorCode == PopReceiptMismatch)
        {
            // Already deleted (404), or delivered again under a newer pop receipt (400 PopReceiptMismatch):
            // the receipt has expired, and completing it is a no-op by contract.
        }
    }
}
