// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>
/// Keeps an operator claim and a takeover of the same owner from overlapping. A takeover proves the claim token
/// of every agent the owner holds and then links a passkey; an operator claim binds another agent to the owner.
/// The two write to different tables, so neither can be made conditional on the other. Instead each records its
/// mark first and only then looks for the other's (<see cref="OwnerChange"/>): if they overlap, at least one sees
/// the other and stops before changing anything. A mark counts for longer than its side can take to finish.
/// </summary>
public static class OwnerChangeGuard
{
    /// <summary>How long an operator claim's mark stops a takeover: twice the claim job's five-minute limit.</summary>
    public static readonly TimeSpan OperatorClaimWindow = TimeSpan.FromMinutes(10);

    /// <summary>How long a takeover's mark stops an operator claim: twice the longest request (60 seconds).</summary>
    public static readonly TimeSpan TakeoverWindow = TimeSpan.FromMinutes(2);

    /// <summary>Marks an operator claim, then reports whether a takeover of the owner may be linking a passkey now.</summary>
    public static async Task<bool> TakeoverUnderWayAsync(IOwnerCredentialStore credentials, QxId ownerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        await credentials.MarkChangeAsync(ownerId, OwnerChange.OperatorClaim, now, cancellationToken);
        return IsFresh(await credentials.GetChangeAsync(ownerId, OwnerChange.Takeover, cancellationToken), now, TakeoverWindow);
    }

    /// <summary>Marks a takeover, then reports whether an operator claim may be binding an agent to the owner now.</summary>
    public static async Task<bool> OperatorClaimUnderWayAsync(IOwnerCredentialStore credentials, QxId ownerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        await credentials.MarkChangeAsync(ownerId, OwnerChange.Takeover, now, cancellationToken);
        return IsFresh(await credentials.GetChangeAsync(ownerId, OwnerChange.OperatorClaim, cancellationToken), now, OperatorClaimWindow);
    }

    // A mark from a clock that runs ahead still counts.
    private static bool IsFresh(DateTimeOffset? markedAt, DateTimeOffset now, TimeSpan window) => markedAt is { } at && now - at < window;
}
