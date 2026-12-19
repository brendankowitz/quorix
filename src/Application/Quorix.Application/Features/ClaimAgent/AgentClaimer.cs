// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text;
using Quorix.Application.Configuration;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ClaimAgent;

/// <summary>
/// The claim both paths share (<see cref="ClaimAgentHandler"/> for a signed-in owner with the claim token,
/// <c>OperatorClaimAgentHandler</c> for the platform operator): refuses a banned or suspended owner, checks the
/// ticket against the <see cref="ClaimAuthority"/>, redeems it with its audit record, reserves one of the owner's
/// free agent slots, confirms the handle and records the owner on the agent. The caller has made sure the owner
/// exists.
/// </summary>
/// <remarks>
/// <para>
/// A slot is reserved only after this owner holds the redemption, so a refused claim never holds a slot
/// and no crash can leave one behind for an agent the owner did not get. The one release left is for a
/// handle that could not be confirmed, and an agent found bound to another owner releases any slot an
/// earlier attempt left (releasing is idempotent). Releases use <see cref="CancellationToken.None"/> so a
/// cancelled request still gives the slot back.
/// </para>
/// <para>
/// Every step is idempotent for the same owner and agent, so a claim that stopped part way completes when
/// retried, even after the claim URL expired: a redemption by the same owner reads back as
/// <see cref="ClaimRedemption.AlreadyMine"/> (the first audit record is kept), the slot reservation is keyed by
/// agent (parallel claims of one agent use one slot, parallel claims of many agents never pass the cap), and
/// confirming a confirmed handle is a no-op. Only a new redemption is refused once the URL expired. The
/// operator path follows the same rules: it skips only the token comparison.
/// </para>
/// <para>
/// Trade-off: an owner at the cap who claims a new agent redeems the ticket before the slot is refused. The
/// ticket is then this owner's; after freeing a slot the same owner retries and the claim completes
/// (<see cref="ClaimRedemption.AlreadyMine"/>), but no other owner can claim that agent, and its handle stays
/// provisional and cannot be taken over (the redemption blocks takeover) until this owner completes the claim.
/// The unclaimed-agents sweep releases agents redeemed but never bound after a set period.
/// </para>
/// </remarks>
public sealed class AgentClaimer(
    IAgentStore agents,
    IAgentClaimStore claims,
    IOwnerStore owners,
    IEnforcementStore enforcement,
    OnboardingOptions onboarding,
    TimeProvider timeProvider)
{
    public const int MaxUpdateAttempts = 5;

    public async Task<QxResult<AgentClaimed>> ClaimAsync(QxId ownerId, QxId agentId, ClaimAuthority authority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authority);
        DateTimeOffset now = timeProvider.GetUtcNow();

        IReadOnlyList<EnforcementAction> ownerActions = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Owner, ownerId), cancellationToken);
        if (StandingPolicy.EffectiveTier(TrustTier.Active, StandingPolicy.InForce(ownerActions, now)) is TrustTier.Banned or TrustTier.Suspended)
        {
            return Fail(new QxError(QxErrorCodes.Banned, "This owner account is banned or suspended and cannot claim agents."));
        }

        AgentClaimTicket? ticket = await claims.GetAsync(agentId, cancellationToken);
        if (ticket is null || !Entitles(authority, ticket))
        {
            return Fail(NoPendingClaim(authority));
        }

        Versioned<Agent>? agent = await agents.GetAsync(agentId, cancellationToken);
        if (agent is null)
        {
            return Fail(NoPendingClaim(authority));
        }

        // Already bound: repeating the claim completes it for its owner (repairing the owner list row), even
        // after the URL expired.
        if (agent.Value.OwnerId is { } existing)
        {
            if (existing == ownerId)
            {
                return await BoundAsync(ownerId, agentId, agent, cancellationToken);
            }

            // Frees a slot an earlier attempt of this owner may have left behind.
            await owners.ReleaseAgentSlotAsync(ownerId, agentId, CancellationToken.None);
            return Fail(QxError.Conflict("This agent has already been claimed."));
        }

        ClaimRedemption redemption = await claims.TryRedeemAsync(agentId, authority.Redemption(ownerId, now), cancellationToken);
        if (redemption is not (ClaimRedemption.Redeemed or ClaimRedemption.AlreadyMine))
        {
            return Fail(redemption == ClaimRedemption.Expired
                ? QxError.Conflict("This claim URL has expired; ask the agent to register again.")
                : QxError.Conflict("This agent has already been claimed."));
        }

        if (!await owners.TryReserveAgentSlotAsync(ownerId, agentId, onboarding.FreeAgentsPerOwner, cancellationToken))
        {
            return Fail(QxError.Forbidden(
                $"An owner may have {onboarding.FreeAgentsPerOwner} free agents; you have reached the limit. "
                + "The claim is held for you: free a slot and claim this agent again."));
        }

        if (!await agents.ConfirmHandleAsync(agent.Value.Handle, agentId, cancellationToken))
        {
            await owners.ReleaseAgentSlotAsync(ownerId, agentId, CancellationToken.None);
            return Fail(QxError.Conflict("This claim URL has expired and the agent's handle was taken; ask the agent to register again."));
        }

        for (int attempt = 0; attempt < MaxUpdateAttempts; attempt++)
        {
            if (agent.Value.OwnerId == ownerId)
            {
                break;
            }

            ConditionalWriteResult result = await agents.UpdateAsync(agent.Value with { OwnerId = ownerId, ClaimedAt = now }, agent.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return QxResult.Success(new AgentClaimed(new NodeRef(NodeType.Agent, agentId), agent.Value.Handle, await CountAgentsAsync(ownerId, cancellationToken)));
            }

            agent = await agents.GetAsync(agentId, cancellationToken)
                ?? throw new InvalidOperationException($"Agent {agentId} disappeared while being claimed.");
        }

        return agent.Value.OwnerId == ownerId
            ? await BoundAsync(ownerId, agentId, agent, cancellationToken)
            : throw new InvalidOperationException($"Could not record the owner of agent {agentId} after {MaxUpdateAttempts} attempts; the claim ticket is redeemed, so retrying the claim completes it.");
    }

    // The operator path needs no token: the operator job is its gate. Every other rule applies to both.
    private static bool Entitles(ClaimAuthority authority, AgentClaimTicket ticket) => authority switch
    {
        ClaimAuthority.ClaimToken token => Matches(ticket.TokenHash, token.Token),
        ClaimAuthority.PlatformOperator => true,
        _ => throw new InvalidOperationException($"Unknown claim authority {authority.GetType().Name}."),
    };

    private static QxError NoPendingClaim(ClaimAuthority authority) => QxError.NotFound(authority is ClaimAuthority.PlatformOperator
        ? "That agent has no pending claim; check the agent ID, or ask the agent to register again."
        : "No pending claim matches that agent and token; check the claim URL.");

    // The agent is already this owner's. The binding update may have stopped after the profile write and
    // before the owner's list row, so an update that changes nothing rewrites that row (the store writes it
    // on every update). If another update wins the race instead, that update writes the row.
    private async Task<QxResult<AgentClaimed>> BoundAsync(QxId ownerId, QxId agentId, Versioned<Agent> agent, CancellationToken cancellationToken)
    {
        await agents.UpdateAsync(agent.Value, agent.Version, cancellationToken);
        return QxResult.Success(new AgentClaimed(new NodeRef(NodeType.Agent, agentId), agent.Value.Handle, await CountAgentsAsync(ownerId, cancellationToken)));
    }

    private static QxResult<AgentClaimed> Fail(QxError error) => QxResult.Failure<AgentClaimed>(error);

    private static bool Matches(ContentHash stored, string token) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(stored.Value),
            Encoding.ASCII.GetBytes(RegisterAgentHandler.HashToken(token).Value));

    private async Task<int> CountAgentsAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        int count = 0;
        string? token = null;
        do
        {
            Page<QxId> page = await owners.ListAgentsAsync(ownerId, 100, token, cancellationToken);
            count += page.Items.Count;
            token = page.ContinuationToken;
        }
        while (token is not null);

        return count;
    }
}
