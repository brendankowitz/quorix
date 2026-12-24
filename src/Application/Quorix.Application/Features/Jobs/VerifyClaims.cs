// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Scheduled job: moves on the claims that wait for two trusted verifiers (Amendment A1, section 5), at most
/// <see cref="VerifyClaimsHandler.MaxPerRun"/> a run: draws and replaces verifiers, records the verdict two of them agree
/// on, and hands a disagreement to the jury.
/// </summary>
public sealed record VerifyClaims : IRequest<QxResult<JobRun>>;
