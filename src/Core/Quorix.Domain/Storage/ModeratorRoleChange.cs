// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// One operator request to give an owner the moderator role or take it away. <see cref="Order"/> places it among
/// all requests for that owner: the operator's workflow numbers its runs, and a later run has a greater number.
/// The store applies a request only if no request with a greater number has been applied, so a request that
/// arrives late (its run was cancelled, or lost track of its job) cannot undo a newer one.
/// </summary>
public sealed record ModeratorRoleChange
{
    public ModeratorRoleChange(QxId ownerId, bool moderator, string changedBy, DateTimeOffset changedAt, long order)
    {
        if (!AgentClaimRedemption.IsValidOperatorName(changedBy))
        {
            throw new ArgumentException($"A moderator role change names its operator ({AgentClaimRedemption.OperatorNameRule}).", nameof(changedBy));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(order);
        OwnerId = ownerId;
        Moderator = moderator;
        ChangedBy = changedBy;
        ChangedAt = changedAt;
        Order = order;
    }

    public QxId OwnerId { get; }

    /// <summary>True to assign the role, false to revoke it.</summary>
    public bool Moderator { get; }

    public string ChangedBy { get; }

    public DateTimeOffset ChangedAt { get; }

    /// <summary>The request's place among the requests for this owner; positive, greater for a later request.</summary>
    public long Order { get; }
}
