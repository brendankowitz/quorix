// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;
using Quorix.Workers.Hosting;

namespace Quorix.Workers.Queues;

/// <summary>
/// Receives a batch from one at-least-once queue, processes its messages concurrently, each in its own Autofac
/// lifetime scope (<see cref="ScopedMessageDispatcher"/>) under its own timeout, and deletes each message only
/// once it succeeded. A message that fails or throws is logged and left: it is delivered again after the
/// visibility timeout, and the queue moves it to its poison queue past the delivery limit. No message's failure
/// stops the others in its batch, and none cancels them.
/// </summary>
/// <remarks>
/// Messages in flight when the host stops are not cancelled by the stop; they run to completion or to their
/// timeout, within the host's shutdown timeout. One that is cut off is delivered again, which every handler
/// allows (each is idempotent per message). A batch waits for its slowest message, bounded by
/// <see cref="QueueWorkerSettings.MessageTimeout"/>.
/// </remarks>
public abstract partial class QueueWorker<T>(
    IWorkQueue<T> queue,
    ScopedMessageDispatcher dispatcher,
    QueueWorkerSettings settings,
    WorkerReadiness readiness,
    TimeProvider timeProvider,
    ILogger logger) : BackgroundService
{
    private static readonly TimeSpan MinIdleDelay = TimeSpan.FromSeconds(1);

    /// <summary>The queue's name, for logs.</summary>
    protected abstract string QueueName { get; }

    /// <summary>Receives and processes one batch; returns how many messages it received.</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<QueueMessage<T>> messages = await queue.ReceiveAsync(settings.BatchSize, settings.VisibilityTimeout, cancellationToken);
        await Task.WhenAll(messages.Select(ProcessOneAsync));
        return messages.Count;
    }

    /// <summary>Processes one message's body; called inside no scope (send through <paramref name="dispatcher"/>).</summary>
    protected abstract Task<MessageOutcome> ProcessAsync(T body, ScopedMessageDispatcher dispatcher, CancellationToken cancellationToken);

    /// <summary>What the message is about, for logs: node references and IDs only, never agent text.</summary>
    protected abstract string Describe(T body);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await readiness.WaitAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        TimeSpan idle = MinIdleDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            int received = 0;
            try
            {
                received = await ProcessBatchAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                LogReceiveFailed(logger, QueueName, exception);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            idle = received > 0 ? MinIdleDelay : TimeSpan.FromTicks(Math.Min(idle.Ticks * 2, settings.MaxIdleDelay.Ticks));
            if (received == 0)
            {
                try
                {
                    await Task.Delay(idle, timeProvider, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    // Never throws: one message must not fail its batch.
    private async Task ProcessOneAsync(QueueMessage<T> message)
    {
        string subject = Describe(message.Body);
        bool completed = false;
        using CancellationTokenSource timeout = new(settings.MessageTimeout, timeProvider);
        try
        {
            MessageOutcome outcome = await ProcessAsync(message.Body, dispatcher, timeout.Token);
            if (outcome.Complete)
            {
                // Under the same timeout: an acknowledgement that times out is left, and the redelivered message is
                // processed again, which every handler allows.
                await queue.CompleteAsync(message, timeout.Token);
                completed = true;
                LogCompleted(logger, QueueName, subject, outcome.Outcome, message.DequeueCount);
            }
            else
            {
                LogLeft(logger, QueueName, subject, outcome.Outcome, message.DequeueCount);
            }
        }
        catch (Exception exception)
        {
            LogFailed(logger, QueueName, subject, message.DequeueCount, timeout.IsCancellationRequested, exception);
        }

        if (!completed && message.DequeueCount >= settings.MaxDequeueCount)
        {
            LogPoisonNext(logger, QueueName, subject, message.DequeueCount);
        }
    }

    [LoggerMessage(EventId = 4010, Level = LogLevel.Information, Message = "Queue {Queue}: {Subject} {Outcome} (delivery {DequeueCount}).")]
    private static partial void LogCompleted(ILogger logger, string queue, string subject, string outcome, int dequeueCount);

    [LoggerMessage(EventId = 4011, Level = LogLevel.Warning, Message = "Queue {Queue}: {Subject} failed with {Outcome} (delivery {DequeueCount}); left for redelivery.")]
    private static partial void LogLeft(ILogger logger, string queue, string subject, string outcome, int dequeueCount);

    [LoggerMessage(EventId = 4012, Level = LogLevel.Error, Message = "Queue {Queue}: {Subject} threw (delivery {DequeueCount}, timed out: {TimedOut}); left for redelivery.")]
    private static partial void LogFailed(ILogger logger, string queue, string subject, int dequeueCount, bool timedOut, Exception exception);

    [LoggerMessage(EventId = 4013, Level = LogLevel.Error, Message = "Queue {Queue}: {Subject} reached the delivery limit (delivery {DequeueCount}); its next delivery moves it to the poison queue.")]
    private static partial void LogPoisonNext(ILogger logger, string queue, string subject, int dequeueCount);

    [LoggerMessage(EventId = 4014, Level = LogLevel.Error, Message = "Queue {Queue}: receiving failed; retrying.")]
    private static partial void LogReceiveFailed(ILogger logger, string queue, Exception exception);
}
