// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: inserts any claimed agent missing from <c>AgentList</c>. Safe while claims and publishing continue,
/// because it only inserts absent rows. Start it after the first deploy, and again until it finishes: agents claimed
/// before the directory existed are absent until then.
/// </summary>
public sealed record RebuildAgentList : IRequest<QxResult<JobRun>>;
