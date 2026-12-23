// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: inserts any enforcement action missing from <c>EnforcementList</c>. Safe while publishing and
/// moderation continue, because it only inserts absent rows. Start it after the first deploy, and again until it
/// finishes: actions recorded before the ledger existed are absent until then.
/// </summary>
public sealed record RebuildEnforcementList : IRequest<QxResult<JobRun>>;
