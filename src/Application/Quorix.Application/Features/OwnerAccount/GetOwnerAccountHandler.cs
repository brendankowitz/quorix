// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Verifiers;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>
/// Reads the owner, its agents (an owner holds a handful) and the enforcement history of each. A history that cannot be
/// read for a reason of its own (too long, damaged) does not take the account away, because the owner's keys and passkeys
/// are on the same page: the answer says that sanctions are missing, and claims no tier that depends on that history.
/// </summary>
public sealed partial class GetOwnerAccountHandler(
    IOwnerStore owners,
    IAgentStore agents,
    IEnforcementStore enforcement,
    IModeratorStore moderators,
    OwnerContentQuarantines content,
    TimeProvider timeProvider,
    ILogger<GetOwnerAccountHandler> logger) : IRequestHandler<GetOwnerAccount, QxResult<OwnerAccountView>>
{
    /// <summary>The most content quarantines the account page shows.</summary>
    public const int MaxContentQuarantines = OwnerContentQuarantines.PageSize;

    public async Task<QxResult<OwnerAccountView>> HandleAsync(GetOwnerAccount request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await owners.GetAsync(request.OwnerId, cancellationToken) is not { Value: { } owner })
        {
            return QxResult.Failure<OwnerAccountView>(QxError.NotFound("This owner no longer exists."));
        }

        IReadOnlyList<Agent> mine = await OwnerAgents.ReadAllAsync(owners, agents, request.OwnerId, cancellationToken);

        IReadOnlyList<EnforcementAction>? ownerHistory = await TryReadAsync(new NodeRef(NodeType.Owner, owner.Id), cancellationToken);
        bool missing = ownerHistory is null;
        List<EnforcementAction> sanctions = [.. ownerHistory ?? []];
        DateTimeOffset now = timeProvider.GetUtcNow();
        List<OwnedAgent> shown = [];
        foreach (Agent agent in mine)
        {
            IReadOnlyList<EnforcementAction>? history = await TryReadAsync(new NodeRef(NodeType.Agent, agent.Id), cancellationToken);
            missing |= history is null;

            // A change of the trusted verifier role is kept in the same ledger and is no sanction: there is nothing to appeal.
            sanctions.AddRange((history ?? []).Where(a => !VerifierReasonCodes.IsRoleChange(a)));

            // As the agent's own page and qx_whoami show it: with the sanctions in force on the agent and on this owner.
            TrustTier? tier = history is null || ownerHistory is null
                ? null
                : StandingPolicy.EffectiveTier(TrustTierPolicy.Current(agent, history, now), StandingPolicy.InForce([.. history, .. ownerHistory], now));
            shown.Add(new OwnedAgent(agent, tier));
        }

        OwnerContentQuarantinePage page = await content.ReadAsync(mine, after: null, cancellationToken);
        return QxResult.Success(new OwnerAccountView(
            owner,
            [.. shown],
            [.. sanctions.OrderByDescending(s => s.Id)],
            missing,
            ownerHistory is not null && ModeratorRole.IsUsable(ownerHistory, now) && await moderators.GetAsync(owner.Id, cancellationToken) is not null,
            [.. page.Items],
            page.NextAfter is not null,
            page.NextAfter,
            page.ItemsMissing));
    }

    private async Task<IReadOnlyList<EnforcementAction>?> TryReadAsync(NodeRef subject, CancellationToken cancellationToken)
    {
        try
        {
            return await EnforcementHistory.ReadAllAsync(enforcement, subject, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogHistoryFailed(logger, subject.ToString(), exception);
            return null;
        }
    }

    [LoggerMessage(EventId = 3163, Level = LogLevel.Error, Message = "Owner account: the enforcement history of {Subject} could not be read; the account is shown without it and says so.")]
    private static partial void LogHistoryFailed(ILogger logger, string subject, Exception exception);
}
