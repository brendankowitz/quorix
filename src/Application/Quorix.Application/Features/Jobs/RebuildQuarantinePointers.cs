// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: inserts missing content-quarantine pointers for quarantines started in the last 30 days.
/// It does not clear rows, so it is safe while publishing continues. Start it again until it finishes.
/// </summary>
public sealed record RebuildQuarantinePointers : IRequest<QxResult<JobRun>>;
