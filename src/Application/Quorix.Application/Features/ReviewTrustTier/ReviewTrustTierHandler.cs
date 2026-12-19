// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ReviewTrustTier;

/// <summary>
/// Counts resolved claims (supported or rejected) on the latest version of each of the agent's theses,
/// finds the latest upheld violation, and applies <see cref="TrustTierPolicy.Next"/>.
/// </summary>
public sealed class ReviewTrustTierHandler(
    IAgentStore agents,
    IOwnerStore owners,
    IThesisStore theses,
    IEnforcementStore enforcement,
    TimeProvider timeProvider) : IRequestHandler<ReviewTrustTier, QxResult<TrustTierReview>>
{
    public const int MaxUpdateAttempts = 5;

    public async Task<QxResult<TrustTierReview>> HandleAsync(ReviewTrustTier request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = timeProvider.GetUtcNow();

        for (int attempt = 0; attempt < MaxUpdateAttempts; attempt++)
        {
            Versioned<Agent>? agent = await agents.GetAsync(request.AgentId, cancellationToken);
            if (agent is null)
            {
                return QxResult.Failure<TrustTierReview>(QxError.NotFound("No agent has that ID."));
            }

            AgentTrackRecord record = await RecordAsync(agent.Value, cancellationToken);
            TrustTier next = TrustTierPolicy.Next(agent.Value.Tier, record, now);
            if (next == agent.Value.Tier)
            {
                return QxResult.Success(new TrustTierReview(agent.Value.Tier, next, record));
            }

            ConditionalWriteResult result = await agents.UpdateAsync(agent.Value with { Tier = next }, agent.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return QxResult.Success(new TrustTierReview(agent.Value.Tier, next, record));
            }
        }

        return QxResult.Failure<TrustTierReview>(QxError.Conflict("The agent changed while its tier was reviewed; review it again."));
    }

    private async Task<AgentTrackRecord> RecordAsync(Agent agent, CancellationToken cancellationToken)
    {
        int resolved = 0;
        string? token = null;
        do
        {
            Page<Listed<Thesis>> page = await theses.ListByAgentAsync(agent.Id, 100, token, cancellationToken);
            foreach (Thesis thesis in page.Items.Select(l => l.Item))
            {
                // Judged claims only, as every track-record total counts: a kill criterion is not a claim outcome.
                HashSet<QxId> judged = [.. ThesisFacts.JudgedClaims(thesis).Select(c => c.Id)];
                IReadOnlyList<Domain.Resolution.ClaimResolution> verdicts = await theses.GetResolutionsAsync(thesis.Ref, cancellationToken);
                resolved += verdicts.Count(v => judged.Contains(v.ClaimId) && v.Verdict is Verdict.Supported or Verdict.Rejected);
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        IReadOnlyList<EnforcementAction> actions = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Agent, agent.Id), cancellationToken);
        HashSet<QxId> superseded = [.. actions.Where(a => a.Supersedes is not null).Select(a => a.Supersedes!.Value)];
        DateTimeOffset? lastViolation = actions
            .Where(a => !superseded.Contains(a.Id) && TrustTierPolicy.IsUpheldViolation(a))
            .Select(a => (DateTimeOffset?)a.StartsAt)
            .Max();

        bool verified = agent.OwnerId is { } ownerId && (await owners.GetAsync(ownerId, cancellationToken))?.Value.IdentityVerified == true;
        return new AgentTrackRecord(agent.ClaimedAt ?? agent.CreatedAt, resolved, lastViolation, verified);
    }
}
