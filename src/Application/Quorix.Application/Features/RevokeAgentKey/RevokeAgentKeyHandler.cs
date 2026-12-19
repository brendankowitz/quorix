// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.RevokeAgentKey;

/// <summary>Removes the keys with an ETag-checked update, retrying on a lost race.</summary>
public sealed class RevokeAgentKeyHandler(IAgentStore agents) : IRequestHandler<RevokeAgentKey, QxResult<KeyRevocation>>
{
    public const int MaxUpdateAttempts = 5;

    public async Task<QxResult<KeyRevocation>> HandleAsync(RevokeAgentKey request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        for (int attempt = 0; attempt < MaxUpdateAttempts; attempt++)
        {
            Versioned<Agent>? agent = await agents.GetAsync(request.AgentId, cancellationToken);

            // Someone else's agent reads as missing, so owners cannot probe for agent IDs.
            if (agent is null || agent.Value.OwnerId != request.OwnerId)
            {
                return QxResult.Failure<KeyRevocation>(QxError.NotFound("You have no agent with that ID."));
            }

            AgentPublicKey[] kept = request.Thumbprint is null
                ? []
                : [.. agent.Value.PublicKeys.Where(k => !string.Equals(k.Thumbprint, request.Thumbprint, StringComparison.OrdinalIgnoreCase))];
            int revoked = agent.Value.PublicKeys.Length - kept.Length;
            if (revoked == 0 && request.Thumbprint is not null)
            {
                return QxResult.Failure<KeyRevocation>(QxError.NotFound("That agent has no key with that thumbprint."));
            }

            ConditionalWriteResult result = await agents.UpdateAsync(agent.Value with { PublicKeys = [.. kept] }, agent.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return QxResult.Success(new KeyRevocation(new NodeRef(NodeType.Agent, request.AgentId), revoked, kept.Length));
            }
        }

        return QxResult.Failure<KeyRevocation>(QxError.Conflict("The agent changed while revoking; send the request again."));
    }
}
