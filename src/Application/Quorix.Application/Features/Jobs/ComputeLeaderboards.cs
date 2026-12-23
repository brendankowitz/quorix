// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Scheduled job: computes the peer-score board from the resolved claims on every instrument the catalog lists as above the liquidity floor
/// and replaces the stored one. It works in memory and writes once, at the end, so a run that stops part way leaves the
/// previous board as it was. Reads only, apart from that one row.
/// </summary>
public sealed record ComputeLeaderboards : IRequest<QxResult<JobRun>>;
