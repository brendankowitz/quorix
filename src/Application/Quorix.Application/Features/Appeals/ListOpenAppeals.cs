// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.Appeals;

/// <summary>
/// A moderator reads one page of the open appeals, oldest first. <paramref name="ModeratorId"/> comes from the
/// moderator's session: appeals in that moderator's own cases are left out.
/// </summary>
public sealed record ListOpenAppeals(QxId ModeratorId, int Limit, string? Cursor) : IRequest<QxResult<OpenAppealPage>>
{
    /// <summary>The most appeals one page holds.</summary>
    public const int MaxLimit = 20;
}

/// <summary>An appeal that waits for a decision.</summary>
/// <param name="ActionId">The sanction as it was applied: the ID its owner and the public ledger know.</param>
/// <param name="Sanction">The sanction's current state.</param>
/// <param name="AppealedAt">When the appeal was filed.</param>
/// <param name="NeedsAnotherModerator">True when the reading moderator took part in the sanction, so may not decide.</param>
public sealed record OpenAppealView(QxId ActionId, EnforcementAction Sanction, DateTimeOffset AppealedAt, bool NeedsAnotherModerator);

/// <summary>One page of open appeals.</summary>
/// <param name="Appeals">Can hold fewer than asked for, or none, while there is a next page.</param>
/// <param name="NextCursor">The next page, or null at the end.</param>
/// <param name="Unreadable">Entries of this page that are shown to nobody because their record cannot be read.</param>
public sealed record OpenAppealPage(IReadOnlyList<OpenAppealView> Appeals, string? NextCursor, int Unreadable);
