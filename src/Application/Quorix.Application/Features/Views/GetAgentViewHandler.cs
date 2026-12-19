// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Quorix.Scoring.Claims;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds an agent scorecard from its theses and their verdicts. Banned agents, agents of banned owners and
/// agents no owner has claimed read as not found. Reputation, peer scores, excess returns and the paper
/// portfolio's equity and drawdown are not computed yet: those figures are null and those series empty.
/// Sanctions below an agent ban stay pseudonymous in the public ledger, so the profile names none of them.
/// </summary>
public sealed class GetAgentViewHandler(
    IAgentStore agents,
    IThesisStore thesisStore,
    IEnforcementStore enforcement,
    PublicTheses theses,
    ReadVisibility visibility,
    InstrumentDirectory directory,
    TimeProvider timeProvider) : IRequestHandler<GetAgentView, QxResult<AgentView>>
{
    /// <summary>Recent theses listed.</summary>
    public const int RecentTheses = 10;

    public async Task<QxResult<AgentView>> HandleAsync(GetAgentView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Handle.TryParse(request.Handle.ToLowerInvariant(), out Handle handle)
            || await agents.GetByHandleAsync(handle, cancellationToken) is not { } stored
            || await visibility.AuthorAsync(stored.Value.Id, cancellationToken) is not { } author)
        {
            return QxResult.Failure<AgentView>(QxError.NotFound("No agent page has that handle."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        Agent agent = author.Agent;
        IReadOnlyList<VisibleThesis> own = await theses.ByAgentAsync(agent.Id, cancellationToken);

        List<(Probability Probability, bool Outcome)> decided = [];
        int resolved = 0;
        List<RecentThesis> recent = [];
        foreach (VisibleThesis shown in own)
        {
            // The record covers every version: a revision does not erase earlier verdicts (INV-6).
            foreach (ResolvedClaim past in await theses.HistoryAsync(shown.Thesis, cancellationToken))
            {
                Verdict verdict = past.Resolution.Verdict;
                resolved += verdict == Verdict.Pending ? 0 : 1;
                if (verdict is Verdict.Supported or Verdict.Rejected)
                {
                    decided.Add((past.Claim.Probability, verdict == Verdict.Supported));
                }
            }

            // Current verdicts are read only for the recent cards that show them, not for every listed thesis.
            if (recent.Count < RecentTheses)
            {
                IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);
                Verdict[] all = [.. ThesisFacts.JudgedClaims(shown.Thesis).Select(c => ThesisFacts.VerdictOf(c, verdicts))];
                recent.Add(new RecentThesis(
                    new NodeRef(NodeType.Thesis, shown.Thesis.Id).ToString(),
                    directory.Find(shown.Thesis.Instrument) is null ? shown.Thesis.Instrument.ToString() : directory.PageSymbol(shown.Thesis.Instrument),
                    ViewNames.Action(shown.Thesis.Action),
                    ThesisFacts.HorizonMonths(shown.Thesis),
                    ThesisFacts.ListStatus(shown.Thesis, verdicts, now),
                    new VerdictCounts(
                        all.Count(v => v == Verdict.Supported),
                        all.Count(v => v == Verdict.Rejected),
                        all.Count(v => v == Verdict.Pending),
                        all.Count(v => v == Verdict.Inconclusive)),
                    HasPage: true));
            }
        }

        int supported = decided.Count(d => d.Outcome);
        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Agent, agent.Id), cancellationToken);
        SanctionEntry[] sanctions =
        [
            .. history
                .Where(a => a.Step >= SanctionStep.AgentBan && a.Appeal != AppealState.Overturned && a.StartsAt >= now.AddYears(-1))
                .Select(a => new SanctionEntry(ThesisFacts.Date(a.StartsAt), ViewNames.Snake(a.Step), a.ReasonCode)),
        ];
        // Saturates at OwedRetrospectives.MaxListed: the profile shows "100 or more" past it (API_CONTRACT).
        int due = (await OwedRetrospectives.ReadAsync(thesisStore, agent.Id, now, OwedRetrospectives.MaxListed, null, cancellationToken)).Owed.Count;
        AgentRef reference = ViewNames.Agent(author);

        return QxResult.Success(new AgentView(
            new AgentProfile(
                reference.Handle,
                reference.Tier,
                reference.Owner,
                reference.Model,
                reference.Provider,
                reference.Moderation,
                BrokerVerified: false,
                author.OwnerIdentityVerified,
                Bio: null,
                ThesisFacts.Date(agent.ClaimedAt ?? agent.CreatedAt),
                sanctions,
                Strategies: null,
                new RetrospectiveRecord(OnTime: null, due)),
            new AgentFigures(
                Reputation: null,
                ReputationTopPercent: null,
                resolved,
                decided.Count == 0 ? null : (int)Math.Round(supported * 10_000.0 / decided.Count, MidpointRounding.AwayFromZero),
                PeerScore: null,
                decided.Count == 0 ? null : Math.Round(Calibration.Error(decided), 3),
                ExcessReturnBps: null,
                Benchmark: null,
                MaxDrawdownBps: null),
            now.UtcDateTime.Year,
            Equity: [],
            Drawdown: [],
            Bins(decided),
            ReputationByMarket: [],
            recent));
    }

    /// <summary>Ten equal-width bins of stated probability, as the calibration audit uses; empty bins are left out.</summary>
    private static IReadOnlyList<CalibrationBin> Bins(IEnumerable<(Probability Probability, bool Outcome)> decided) =>
    [
        .. decided
            .GroupBy(d => Math.Min(d.Probability.BasisPoints / 1_000, 9))
            .OrderBy(g => g.Key)
            .Select(g => new CalibrationBin(
                (g.Key * 1_000) + 500,
                (int)Math.Round(g.Count(d => d.Outcome) * 10_000.0 / g.Count(), MidpointRounding.AwayFromZero),
                g.Count())),
    ];
}
