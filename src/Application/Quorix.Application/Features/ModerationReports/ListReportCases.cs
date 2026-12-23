// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>
/// A moderator reads one page of the open report cases. <paramref name="ModeratorId"/> comes from the moderator's
/// session: cases about that moderator's own agents or their content are left out.
/// </summary>
public sealed record ListReportCases(QxId ModeratorId, int Limit, string? Cursor) : IRequest<QxResult<ReportCasePage>>
{
    /// <summary>The most cases one page holds.</summary>
    public const int MaxLimit = 20;
}
