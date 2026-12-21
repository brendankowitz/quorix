// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Features.ClaimAgent;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Results;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.PreviewClaim;

/// <summary>
/// Checks the token against the ticket's stored hash in constant time, then reads the agent, its redemption and
/// (for an operator claim) whether the owner has a passkey.
/// </summary>
/// <remarks>
/// Takeover is offered only when all of these hold: the ticket was redeemed by the platform operator, the agent
/// is still bound to the owner that redemption names, and that owner has no passkey. The token was issued to
/// whoever registered the agent and the operator claim never used it, so holding it is the same proof a claim
/// needs. The owner's other agents are returned because a takeover needs the token of each (the caller checks); the
/// API shows the token holder their number only.
/// The offer is a reading, not a grant: the credential store links the first passkey insert-if-absent.
/// </remarks>
public sealed class PreviewClaimHandler(
    IAgentStore agents,
    IAgentClaimStore claims,
    IOwnerStore owners,
    IOwnerCredentialStore credentials,
    TimeProvider timeProvider) : IRequestHandler<PreviewClaim, QxResult<ClaimPreview>>
{
    public async Task<QxResult<ClaimPreview>> HandleAsync(PreviewClaim request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.ClaimToken) || request.ClaimToken.Length > ClaimTokens.MaxLength)
        {
            return QxResult.Failure<ClaimPreview>(QxError.Invalid("claim_token", "Send the token from the claim URL exactly as given."));
        }

        AgentClaimTicket? ticket = await claims.GetAsync(request.AgentId, cancellationToken);
        if (ticket is null || !ClaimTokens.Matches(ticket.TokenHash, request.ClaimToken)
            || await agents.GetAsync(request.AgentId, cancellationToken) is not { Value: { } agent })
        {
            return QxResult.Failure<ClaimPreview>(QxError.NotFound("No claim matches that agent and token; check the claim URL."));
        }

        if (agent.OwnerId is not { } ownerId)
        {
            ClaimPreviewState open = timeProvider.GetUtcNow() < ticket.ExpiresAt ? ClaimPreviewState.Pending : ClaimPreviewState.Expired;
            return QxResult.Success(new ClaimPreview(agent, open, ticket.ExpiresAt, null, []));
        }

        AgentClaimRedemption? redemption = await claims.GetRedemptionAsync(request.AgentId, cancellationToken);
        if (redemption is { Method: ClaimMethod.Operator } && redemption.OwnerId == ownerId
            && await credentials.CountPasskeysAsync(ownerId, cancellationToken) == 0
            && await owners.GetAsync(ownerId, cancellationToken) is { Value: { } owner })
        {
            // An unfinished claim could still bind an agent whose token nobody has shown: no takeover until it is resolved.
            OwnerMembership membership = await OwnerAgents.ReadMembershipAsync(owners, agents, ownerId, cancellationToken);
            if (membership.Unresolved.Count == 0)
            {
                IReadOnlyList<Agent> others = [.. membership.Held.Where(a => a.Id != agent.Id)];
                return QxResult.Success(new ClaimPreview(agent, ClaimPreviewState.TakeoverAvailable, ticket.ExpiresAt, owner, others));
            }
        }

        return QxResult.Success(new ClaimPreview(agent, ClaimPreviewState.Claimed, ticket.ExpiresAt, null, []));
    }
}
