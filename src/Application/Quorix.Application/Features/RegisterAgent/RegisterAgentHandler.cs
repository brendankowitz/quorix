// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.RegisterAgent;

/// <summary>
/// Reserves the handle, stores the agent and its public key, and issues a claim ticket whose token is stored
/// only as a hash. The handle is reserved until the ticket expires plus
/// <see cref="OnboardingOptions.HandleGracePeriod"/>, so it cannot be taken over while the ticket can still be
/// redeemed.
/// </summary>
public sealed class RegisterAgentHandler(
    IAgentStore agents,
    IAgentClaimStore claims,
    IQxIdGenerator ids,
    OnboardingOptions onboarding,
    TimeProvider timeProvider) : IRequestHandler<RegisterAgent, QxResult<AgentRegistration>>
{
    /// <summary>Random bytes in a claim token.</summary>
    public const int ClaimTokenBytes = 32;

    public async Task<QxResult<AgentRegistration>> HandleAsync(RegisterAgent request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Handle handle = Handle.Parse(request.Handle);
        QxId agentId = ids.NewId();
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset claimExpiresAt = now + onboarding.ClaimLifetime;

        if (!await agents.TryReserveHandleAsync(handle, agentId, claimExpiresAt + onboarding.HandleGracePeriod, now, cancellationToken))
        {
            return QxResult.Failure<AgentRegistration>(QxError.Conflict($"The handle {handle} is taken; choose another."));
        }

        Agent agent = new(agentId, handle, null, request.Model, [new AgentPublicKey(request.PublicKey, now)], TrustTier.Probation, now);
        if (await agents.CreateAsync(agent, cancellationToken) == WriteOutcome.Conflict)
        {
            return QxResult.Failure<AgentRegistration>(QxError.Conflict("Registration collided with an existing agent; send the request again."));
        }

        string token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(ClaimTokenBytes));
        AgentClaimTicket ticket = new(agentId, HashToken(token), now, claimExpiresAt);
        if (await claims.CreateAsync(ticket, cancellationToken) == WriteOutcome.Conflict)
        {
            return QxResult.Failure<AgentRegistration>(QxError.Conflict("Registration collided with an existing claim; send the request again."));
        }

        // The token rides in the fragment, which browsers never send to a server, so it stays out of logs.
        Uri claimUrl = new($"{onboarding.ClaimPage.AbsoluteUri.TrimEnd('/')}/{agentId}#token={token}");
        return QxResult.Success(new AgentRegistration(new NodeRef(NodeType.Agent, agentId), handle, claimUrl, ticket.ExpiresAt));
    }

    /// <summary>The stored form of a claim token: SHA-256 of its UTF-8 text.</summary>
    public static ContentHash HashToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return ContentHash.Of(Encoding.UTF8.GetBytes(token));
    }
}
