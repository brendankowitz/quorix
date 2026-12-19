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
/// enforcement-action leaf), so a published sanction is always one the store holds. A retry after a
/// failure between the two finds the stored record and completes its (idempotent) log append instead of
/// recording a second one: an apply matching a sanction in force (same network, action, reason,
/// moderator and duration) that started within <see cref="RetryWindow"/> is that sanction's retry, and a
/// lift of an already-lifted sanction returns the recorded lift (a sanction is lifted at most once).
/// </summary>
public sealed class NetworkSanctionHandlers(
    INetworkSanctionStore sanctions,
    ITransparencyLog log,
    IQxIdGenerator ids,
    RulesOptions rules,
    TimeProvider timeProvider)
    : IRequestHandler<ApplyNetworkSanction, QxResult<NetworkSanction>>, IRequestHandler<LiftNetworkSanction, QxResult<NetworkSanction>>
{
    /// <summary>How long after a sanction an identical apply counts as its retry rather than a new sanction.</summary>
    public static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(10);

    public async Task<QxResult<NetworkSanction>> HandleAsync(ApplyNetworkSanction request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = timeProvider.GetUtcNow();
        NetworkSanction? recorded = (await sanctions.ListInForceAsync(now, cancellationToken)).FirstOrDefault(s =>
            s.Network == request.Network && s.Action == request.Action && s.ReasonCode == request.ReasonCode
            && s.ReviewerId == request.ModeratorId && s.EndsAt - s.StartsAt == request.Duration && s.StartsAt >= now - RetryWindow);
        if (recorded is not null)
        {
            return await PublishAsync(recorded, cancellationToken);
        }

        NetworkSanction sanction = new(ids.NewId(), request.Network, request.Action, request.ReasonCode, request.ModeratorId, now, now + request.Duration, rules.CurrentVersion, null);
        return await RecordAsync(sanction, cancellationToken);
    }

    public async Task<QxResult<NetworkSanction>> HandleAsync(LiftNetworkSanction request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await sanctions.GetLiftAsync(request.SanctionId, cancellationToken) is { } lifted)
        {
            return await PublishAsync(lifted, cancellationToken);
        }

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
            // A concurrent lift of the same sanction won: that lift is the answer.
            if (sanction.Supersedes is { } target && await sanctions.GetLiftAsync(target, cancellationToken) is { } lift && lift.Id != sanction.Id)
            {
                return await PublishAsync(lift, cancellationToken);
            }

            // The ID is fresh, so another sanction under it means the generator or storage is broken.
            return QxResult.Failure<NetworkSanction>(QxError.DataIntegrity($"Network sanction {sanction.Id} is already recorded with different content; operators must investigate."));
        }

        return await PublishAsync(sanction, cancellationToken);
    }

    // The log append is idempotent: appending the leaf of an already-logged sanction changes nothing.
    private async Task<QxResult<NetworkSanction>> PublishAsync(NetworkSanction sanction, CancellationToken cancellationToken)
    {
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
