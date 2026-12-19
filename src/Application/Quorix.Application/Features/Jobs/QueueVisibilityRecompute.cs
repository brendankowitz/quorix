// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator command: marks one agent or owner in the visibility outbox (which also adds it to the rebuild's
/// registry) and queues its walk. For subjects sanctioned before the walk existed, and for checking one subject
/// after an incident.
/// </summary>
/// <param name="Subject">The agent or owner.</param>
public sealed record QueueVisibilityRecompute(NodeRef Subject) : IRequest<QxResult<JobRun>>;
