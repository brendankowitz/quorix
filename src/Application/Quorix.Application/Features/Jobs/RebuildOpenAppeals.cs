// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Lists the open appeals that <see cref="Quorix.Application.Appeals.OpenAppeals"/> lacks: those filed before the list existed. A bounded
/// run that resumes where the last one stopped. <see cref="JobRun.Processed"/> counts the entries written; writing one
/// that exists changes nothing, so it is safe while appeals are filed and decided.
/// </summary>
public sealed record RebuildOpenAppeals : IRequest<QxResult<JobRun>>;
