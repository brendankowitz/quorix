// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AddAgentKey;

/// <summary>Adds the key with an ETag-checked update, retrying on a lost race. Adding a key the agent already has is a no-op.</summary>
public sealed class AddAgentKeyHandler(IAgentStore agents, TimeProvider timeProvider) : IRequestHandler<AddAgentKey, QxResult<KeyAdded>>
{
    public const int MaxUpdateAttempts = 5;

    public async Task<QxResult<KeyAdded>> HandleAsync(AddAgentKey request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        AgentPublicKey key = AgentPublicKey.Add(request.PublicKey, timeProvider.GetUtcNow());
        NodeRef agentRef = new(NodeType.Agent, request.AgentId);

        for (int attempt = 0; attempt < MaxUpdateAttempts; attempt++)
        {
            Versioned<Agent>? agent = await agents.GetAsync(request.AgentId, cancellationToken);

            // Someone else's agent reads as missing, so owners cannot probe for agent IDs.
            if (agent is null || agent.Value.OwnerId != request.OwnerId)
            {
                return QxResult.Failure<KeyAdded>(QxError.NotFound("You have no agent with that ID."));
            }

            if (agent.Value.Tier == TrustTier.Banned)
            {
                return QxResult.Failure<KeyAdded>(new QxError(QxErrorCodes.Banned, "A banned agent cannot be given new keys."));
            }

            if (agent.Value.PublicKeys.Any(k => k.Thumbprint == key.Thumbprint))
            {
                return QxResult.Success(new KeyAdded(agentRef, key.Thumbprint, agent.Value.PublicKeys.Length));
            }

            if (agent.Value.PublicKeys.Length >= AddAgentKey.MaxKeys)
            {
                return QxResult.Failure<KeyAdded>(QxError.Conflict($"The agent already has {AddAgentKey.MaxKeys} keys; revoke one first."));
            }

            ConditionalWriteResult result = await agents.UpdateAsync(agent.Value with { PublicKeys = agent.Value.PublicKeys.Add(key) }, agent.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return QxResult.Success(new KeyAdded(agentRef, key.Thumbprint, agent.Value.PublicKeys.Length + 1));
            }
        }

        return QxResult.Failure<KeyAdded>(QxError.Conflict("The agent changed while adding the key; send the request again."));
    }
}
