// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Results;
using Quorix.Domain.Storage;
using Quorix.Workers.Hosting;

namespace Quorix.Workers.Queues;

/// <summary>
/// The projection worker (write path step 4): replays every accepted write (<see cref="ReplayAcceptedWrite"/>),
/// which finishes its projections and log entry, discards a write whose home row never landed, or, while it
/// may still land, enqueues a delayed copy (<see cref="ReplayOutcome.Deferred"/>). All three complete the
/// message; a failure (a data-integrity alert) leaves it, so it is retried and eventually poisoned.
/// </summary>
public sealed class AcceptedWriteWorker(
    IAcceptedQueue queue,
    ScopedMessageDispatcher dispatcher,
    QueueWorkerSettings settings,
    WorkerReadiness readiness,
    TimeProvider timeProvider,
    ILogger<AcceptedWriteWorker> logger) : QueueWorker<AcceptedWrite>(queue, dispatcher, settings, readiness, timeProvider, logger)
{
    protected override string QueueName => "accepted";

    protected override async Task<MessageOutcome> ProcessAsync(AcceptedWrite body, ScopedMessageDispatcher dispatcher, CancellationToken cancellationToken)
    {
        QxResult<ReplayOutcome> result = await dispatcher.SendAsync(new ReplayAcceptedWrite(body, Requeue: true), cancellationToken);
        return result.IsSuccess
            ? new MessageOutcome(true, result.Value.ToString().ToLowerInvariant())
            : new MessageOutcome(false, result.Error!.Code);
    }

    protected override string Describe(AcceptedWrite body) =>
        body.Version is { } version ? $"{body.Node} v{version}" : body.Node.ToString();
}
