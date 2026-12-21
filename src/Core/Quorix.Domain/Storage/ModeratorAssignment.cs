// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>The moderator role held by an owner account: who assigned it (for example <c>github:octocat</c>) and when.</summary>
public sealed record ModeratorAssignment
{
    public ModeratorAssignment(QxId ownerId, string assignedBy, DateTimeOffset assignedAt)
    {
        if (!AgentClaimRedemption.IsValidOperatorName(assignedBy))
        {
            throw new ArgumentException($"A moderator assignment names its operator ({AgentClaimRedemption.OperatorNameRule}).", nameof(assignedBy));
        }

        OwnerId = ownerId;
        AssignedBy = assignedBy;
        AssignedAt = assignedAt;
    }

    public QxId OwnerId { get; }

    public string AssignedBy { get; }

    public DateTimeOffset AssignedAt { get; }
}
