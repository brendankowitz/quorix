// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Scheduled job: settles the claims due in every market (Amendment A1, section 7), at most
/// <see cref="ResolveDueClaimsHandler.MaxPerRun"/> a run. Each due claim is resolved officially when an enabled source
/// covers it and has the data, checked again tomorrow when its source has not published yet, and otherwise kept open
/// for other verification until its window closes.
/// </summary>
public sealed record ResolveDueClaims : IRequest<QxResult<JobRun>>;
