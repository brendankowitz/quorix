// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// One row of the enforcement ledger's listing (<see cref="IEnforcementListStore"/>). It names the sanctioned subject
/// and owner, so it is for the server only: a public read shows none of these fields except the step and the week.
/// </summary>
/// <param name="ListingId">
/// The ID the listing is ordered by. Its time lies in the week the action was decided, at a point only the server can
/// work out, so the order inside a week says nothing about when each action happened.
/// </param>
/// <param name="Tiebreak">
/// Orders two rows with one <paramref name="ListingId"/>, and keeps them apart. Like it, only the server can work it
/// out. The storage key is made of these two and not of the action ID, which holds the time of the action.
/// </param>
/// <param name="ActionId">The original enforcement action; never an appeal or another action that supersedes one.</param>
/// <param name="Subject">The agent, owner or content node the action is against.</param>
/// <param name="Step">The step on the sanctions ladder.</param>
/// <param name="OwnerId">The owner accountable when the row was written; null when it could not be told.</param>
/// <param name="ListedAt">
/// When the row was written (a row rebuilt by an earlier build has the start of its action). Null in a row to insert means now by the
/// store's clock, taken at the insert itself, so that a slow call cannot date the row before it existed. A row that was
/// read always has it. The ledger shows a row only once the week of this time has closed, so a late row does not show
/// when it arrived.
/// </param>
public sealed record EnforcementListEntry(QxId ListingId, ulong Tiebreak, QxId ActionId, NodeRef Subject, SanctionStep Step, QxId? OwnerId, DateTimeOffset? ListedAt);
