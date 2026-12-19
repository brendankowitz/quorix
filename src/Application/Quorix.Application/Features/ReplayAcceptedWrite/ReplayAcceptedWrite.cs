// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ReplayAcceptedWrite;

/// <summary>
/// Run by the projection worker for each message on the accepted queue (write path step 4). Finishes
/// the projections and the log append when the home write landed, and discards the message when it did
/// not. Idempotent: replaying one message any number of times stores one node and one set of edges (INV-12).
/// </summary>
/// <param name="Message">The accepted write.</param>
/// <param name="Requeue">
/// True for the worker: an absent home row that may still land is deferred by enqueuing a copy. False for
/// an API retry resuming its own write: the original message is still queued, so it only reports Deferred.
/// </param>
public sealed record ReplayAcceptedWrite(AcceptedWrite Message, bool Requeue = true) : IRequest<QxResult<ReplayOutcome>>;
