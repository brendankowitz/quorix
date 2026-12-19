// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ClaimAgent;

/// <summary>
/// The signed-in owner's claim: the owner must exist, then <see cref="AgentClaimer"/> verifies the claim token
/// against its stored hash in constant time and completes the claim (see its remarks for the step order,
/// idempotency and slot rules).
/// </summary>
public sealed class ClaimAgentHandler(IOwnerStore owners, AgentClaimer claimer) : IRequestHandler<ClaimAgent, QxResult<AgentClaimed>>
{
    public async Task<QxResult<AgentClaimed>> HandleAsync(ClaimAgent request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (await owners.GetAsync(request.OwnerId, cancellationToken) is null)
        {
            return QxResult.Failure<AgentClaimed>(QxError.Forbidden("Sign in as an owner before claiming an agent."));
        }

        return await claimer.ClaimAsync(request.OwnerId, request.AgentId, new ClaimAuthority.ClaimToken(request.ClaimToken), cancellationToken);
    }
}
