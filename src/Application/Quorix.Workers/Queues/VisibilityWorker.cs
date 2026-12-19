// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.RecomputeVisibility;
using Quorix.Application.Results;
using Quorix.Domain.Storage;
using Quorix.Workers.Hosting;

namespace Quorix.Workers.Queues;

/// <summary>
/// Runs the visibility walk a ban or its overturn queued, one bounded step per message
/// (<see cref="RecomputeVisibility"/>). A step queues its follow-ups before it returns, so the message is
/// completed only after the rest of the walk is durable; a failed step is left and retried.
/// </summary>
public sealed class VisibilityWorker(
    IVisibilityQueue queue,
    ScopedMessageDispatcher dispatcher,
    QueueWorkerSettings settings,
    WorkerReadiness readiness,
    TimeProvider timeProvider,
    ILogger<VisibilityWorker> logger) : QueueWorker<VisibilityWork>(queue, dispatcher, settings, readiness, timeProvider, logger)
{
    protected override string QueueName => "visibility";

    protected override async Task<MessageOutcome> ProcessAsync(VisibilityWork body, ScopedMessageDispatcher dispatcher, CancellationToken cancellationToken)
    {
        QxResult<VisibilityStep> result = await dispatcher.SendAsync(new RecomputeVisibility(body), cancellationToken);
        return result.IsSuccess
            ? new MessageOutcome(true, result.Value.Settled ? "settled" : $"examined {result.Value.Examined}, queued {result.Value.Queued}")
            : new MessageOutcome(false, result.Error!.Code);
    }

    protected override string Describe(VisibilityWork body) =>
        $"{body.Mark.Subject}{(body.Mark.Cause is { } cause ? $" for {cause.Subject} action {cause.ActionId}" : string.Empty)}{(body.ContinuationToken is null ? string.Empty : " (continued)")}";
}
