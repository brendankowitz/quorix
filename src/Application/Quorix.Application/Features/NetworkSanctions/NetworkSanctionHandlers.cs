// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.NetworkSanctions;

/// <summary>
/// Records network sanctions and lifts: the sanction store first, then the transparency log (as an
/// enforcement-action leaf), so a published sanction is always one the store holds. The log append is
/// idempotent, so a retry after a failure between the two completes it.
/// </summary>
public sealed class NetworkSanctionHandlers(
    INetworkSanctionStore sanctions,
    ITransparencyLog log,
    IQxIdGenerator ids,
    RulesOptions rules,
    TimeProvider timeProvider)
    : IRequestHandler<ApplyNetworkSanction, QxResult<NetworkSanction>>, IRequestHandler<LiftNetworkSanction, QxResult<NetworkSanction>>
{
    public async Task<QxResult<NetworkSanction>> HandleAsync(ApplyNetworkSanction request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = timeProvider.GetUtcNow();
        NetworkSanction sanction = new(ids.NewId(), request.Network, request.Action, request.ReasonCode, request.ModeratorId, now, now + request.Duration, rules.CurrentVersion, null);
        return await RecordAsync(sanction, cancellationToken);
    }

    public async Task<QxResult<NetworkSanction>> HandleAsync(LiftNetworkSanction request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = timeProvider.GetUtcNow();
        NetworkSanction? target = (await sanctions.ListInForceAsync(now, cancellationToken)).FirstOrDefault(s => s.Id == request.SanctionId);
        if (target is null)
        {
            return QxResult.Failure<NetworkSanction>(QxError.NotFound("No network sanction with that ID is in force."));
        }

        NetworkSanction lift = new(ids.NewId(), target.Network, NetworkSanctionAction.Lift, request.ReasonCode, request.ModeratorId, now, now, rules.CurrentVersion, target.Id);
        return await RecordAsync(lift, cancellationToken);
    }

    private async Task<QxResult<NetworkSanction>> RecordAsync(NetworkSanction sanction, CancellationToken cancellationToken)
    {
        if (await sanctions.AppendAsync(sanction, cancellationToken) == WriteOutcome.Conflict)
        {
            // The ID is fresh, so another sanction under it means the generator or storage is broken.
            return QxResult.Failure<NetworkSanction>(QxError.DataIntegrity($"Network sanction {sanction.Id} is already recorded with different content; operators must investigate."));
        }

        await log.AppendAsync(new NodeRef(NodeType.EnforcementAction, sanction.Id), null, CanonicalJson.Hash(Published(sanction)), sanction.StartsAt, cancellationToken);
        return QxResult.Success(sanction);
    }

    /// <summary>The logged form: the network as CIDR text, which is the rule itself.</summary>
    private static object Published(NetworkSanction s) => new
    {
        Id = s.Id.ToString(),
        Network = s.Network.ToString(),
        Action = s.Action.ToString(),
        s.ReasonCode,
        ReviewerId = s.ReviewerId.ToString(),
        s.StartsAt,
        s.EndsAt,
        s.RulesVersion,
        Supersedes = s.Supersedes?.ToString(),
    };
}
