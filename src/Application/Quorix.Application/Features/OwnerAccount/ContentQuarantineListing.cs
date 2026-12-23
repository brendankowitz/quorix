// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>One content quarantine from the last 30 days, including one the owner has already appealed.</summary>
/// <param name="ActionId">The quarantine's original action ID. An appeal names this ID.</param>
/// <param name="Subject">The quarantined strategy, thesis, critique, retrospective or learning.</param>
/// <param name="ReasonCode">The machine reason recorded with the quarantine.</param>
/// <param name="StartsAt">When the quarantine started. The 30-day appeal window runs from here.</param>
/// <param name="EndsAt">When the quarantine ends, if it has an end.</param>
/// <param name="Appeal">The appeal state of the current action.</param>
/// <param name="TextVisible">True when the quarantine is no longer in force, so the text is public again.</param>
public sealed record ContentQuarantineListing(
    QxId ActionId,
    NodeRef Subject,
    string ReasonCode,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    AppealState Appeal,
    bool TextVisible)
{
    /// <summary>True when this is a moderator's removal of the content, which has no end, and not a quarantine.</summary>
    public bool Removal { get; init; }
}
