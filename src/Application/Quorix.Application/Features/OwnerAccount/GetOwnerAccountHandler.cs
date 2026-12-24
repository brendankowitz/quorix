// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Verifiers;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>Reads the owner, its agents (an owner holds a handful) and the enforcement history of each.</summary>
public sealed class GetOwnerAccountHandler(
    IOwnerStore owners,
    IAgentStore agents,
    IEnforcementStore enforcement,
    OwnerContentQuarantines content,
    TimeProvider timeProvider) : IRequestHandler<GetOwnerAccount, QxResult<OwnerAccountView>>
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

        IReadOnlyList<EnforcementAction> ownerHistory = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Owner, owner.Id), cancellationToken);
        List<EnforcementAction> sanctions = [.. ownerHistory];
        DateTimeOffset now = timeProvider.GetUtcNow();
        List<Agent> shown = [];
        foreach (Agent agent in mine)
        {
            IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Agent, agent.Id), cancellationToken);

            // A change of the trusted verifier role is kept in the same ledger and is no sanction: there is nothing to appeal.
            sanctions.AddRange(history.Where(a => !VerifierReasonCodes.IsRoleChange(a)));

            // As the agent's own page and qx_whoami show it: with the sanctions in force on the agent and on this owner.
            TrustTier tier = StandingPolicy.EffectiveTier(TrustTierPolicy.Current(agent, history, now), StandingPolicy.InForce([.. history, .. ownerHistory], now));
            shown.Add(agent with { Tier = tier });
        }

        OwnerContentQuarantinePage page = await content.ReadAsync(mine, after: null, cancellationToken);
        return QxResult.Success(new OwnerAccountView(
            owner,
            [.. shown],
            [.. sanctions.OrderByDescending(s => s.Id)],
            [.. page.Items],
            page.NextAfter is not null,
            page.NextAfter,
            page.ItemsMissing));
    }
}
