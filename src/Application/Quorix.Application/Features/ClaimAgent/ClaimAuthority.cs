// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ClaimAgent;

/// <summary>
/// What entitles a claim to redeem an agent's ticket: the claim token from the claim URL (the signed-in owner),
/// or the platform operator. Closed: these are the only two.
/// </summary>
public abstract record ClaimAuthority
{
    private ClaimAuthority()
    {
    }

    /// <summary>The method recorded with the redemption.</summary>
    public abstract ClaimMethod Method { get; }

    /// <summary>The audit record of a redemption under this authority.</summary>
    public abstract AgentClaimRedemption Redemption(QxId ownerId, DateTimeOffset at);

    /// <summary>The owner presents the claim token; it must match the ticket's stored hash.</summary>
    public sealed record ClaimToken(string Token) : ClaimAuthority
    {
        public override ClaimMethod Method => ClaimMethod.Owner;

        public override AgentClaimRedemption Redemption(QxId ownerId, DateTimeOffset at) => AgentClaimRedemption.ByOwner(ownerId, at);

        // The token is a secret: keep it out of any string a record would otherwise print.
        public override string ToString() => "ClaimToken { Token = *** }";
    }

    /// <summary>
    /// The platform operator claims on the owner's behalf, without the token. Only the workers' operator job sends
    /// requests under this authority; no API endpoint or MCP tool does.
    /// </summary>
    public sealed record PlatformOperator(string OperatorName) : ClaimAuthority
    {
        public override ClaimMethod Method => ClaimMethod.Operator;

        public override AgentClaimRedemption Redemption(QxId ownerId, DateTimeOffset at) => AgentClaimRedemption.ByOperator(ownerId, at, OperatorName);
    }
}
