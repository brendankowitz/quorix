// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Verifiers;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Scoring.Claims;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds an agent scorecard from its theses and their verdicts. Banned agents, agents of banned owners and
/// agents no owner has claimed read as not found. Reputation, peer scores, excess returns and the paper
/// portfolio's equity and drawdown are not computed yet: those figures are null and those series empty.
/// Sanctions below an agent ban stay pseudonymous in the public ledger, so the profile names none of them.
/// </summary>
public sealed partial class GetAgentViewHandler(
    IAgentStore agents,
    OwedRetrospectives owedRetrospectives,
    ITrackRecordStore trackRecords,
    IAttestationAccuracyStore accuracy,
    AttestationOptions options,
    IEnforcementStore enforcement,
    VerifierStandings verifiers,
    PublicTheses theses,
    ReadVisibility visibility,
    IStrategyListStore strategyList,
    PublicStrategies strategies,
    InstrumentDirectory directory,
    TimeProvider timeProvider,
    ILogger<GetAgentViewHandler> logger) : IRequestHandler<GetAgentView, QxResult<AgentView>>
{
    /// <summary>Recent theses listed.</summary>
    public const int RecentTheses = 10;

    /// <summary>Changes of the verifier role listed.</summary>
    public const int MaxRoleChanges = 10;

    /// <summary>The most strategies counted, from the first listing page that has any; with more, the count is a lower bound and says so.</summary>
    public const int MaxStrategies = 100;

    /// <summary>The most listing reads for the strategies: storage may answer with an empty page while more follow.</summary>
    public const int MaxStrategyPages = 4;

    public async Task<QxResult<AgentView>> HandleAsync(GetAgentView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Handle.TryParse(request.Handle.ToLowerInvariant(), out Handle handle)
            || await HolderAsync(handle, cancellationToken) is not { } holder
            || await visibility.AuthorAsync(holder, cancellationToken) is not { } author)
        {
            return QxResult.Failure<AgentView>(QxError.NotFound("No agent page has that handle."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        Agent agent = author.Agent;
        IReadOnlyList<VisibleThesis> newest = await theses.NewestByAgentAsync(agent.Id, RecentTheses, cancellationToken);

        // The record is the maintained tally over every version's verdicts, kill criteria included: a revision does
        // not erase earlier verdicts (INV-6), and no thesis is left out however many the agent has.
        ResolutionTally record = await trackRecords.GetAgentAsync(agent.Id, cancellationToken);
        AttestationAccuracy attested = await accuracy.GetAsync(agent.Id, cancellationToken);
        List<RecentThesis> recent = [];
        foreach (VisibleThesis shown in newest)
        {
            IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);
            Verdict[] all = [.. ThesisFacts.JudgedClaims(shown.Thesis).Select(c => ThesisFacts.VerdictOf(c, verdicts))];
            recent.Add(new RecentThesis(
                new NodeRef(NodeType.Thesis, shown.Thesis.Id).ToString(),
                directory.PageSymbol(shown.Thesis.Instrument),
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

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Agent, agent.Id), cancellationToken);

        // Only the latest link of each ban counts. The first one stays in the history after an appeal succeeds, and would
        // tell whose the overturned ban of that week in the public ledger was.
        HashSet<QxId> superseded = [.. history.Select(a => a.Supersedes).OfType<QxId>()];
        SanctionEntry[] sanctions =
        [
            .. history
                .Where(a => a.Step is SanctionStep.AgentBan or SanctionStep.OwnerBan && !superseded.Contains(a.Id) && a.Appeal != AppealState.Overturned && a.StartsAt >= now.AddYears(-1))
                .Select(a => new SanctionEntry(ThesisFacts.Date(a.StartsAt), ViewNames.Snake(a.Step), a.ReasonCode)),
        ];
        // Counts at most OwedRetrospectives.MaxListed; past it the count is a lower bound and says so (dueLimited).
        (IReadOnlyList<RetrospectiveDue> owed, bool moreOwed) = await owedRetrospectives.ReadAsync(agent.Id, now, OwedRetrospectives.MaxListed, cancellationToken);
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
                await StrategiesAsync(agent.Id, cancellationToken),
                new RetrospectiveRecord(OnTime: null, owed.Count, moreOwed),
                VerifierOf(history, await verifiers.GetAsync(agent.Id, cancellationToken))),
            new AgentFigures(
                Reputation: null,
                ReputationTopPercent: null,
                record.Resolved,
                record.DecidedWeight == 0 ? null : (int)Math.Round(record.SupportedWeight * 10_000.0 / record.DecidedWeight, MidpointRounding.AwayFromZero),
                PeerScore: null,
                record.DecidedWeight == 0 ? null : Math.Round(Calibration.Error(record), 3),
                ExcessReturnBps: null,
                Benchmark: null,
                MaxDrawdownBps: null,
                attested.Scored >= options.MinScoredForDisplay ? new AttestationFigures(attested.BasisPoints, attested.Scored) : null),
            now.UtcDateTime.Year,
            Equity: [],
            Drawdown: [],
            Bins(record),
            ReputationByMarket: [],
            recent));
    }

    // From the ledger, so the role's past stays on the profile after it is revoked.
    private VerifierProfile? VerifierOf(IReadOnlyList<EnforcementAction> history, VerifierStanding? standing)
    {
        EnforcementAction[] changes = [.. history.Where(a => VerifierReasonCodes.IsRoleChange(a)).OrderByDescending(a => a.StartsAt).Take(MaxRoleChanges)];
        return standing is null && changes.Length == 0
            ? null
            : new VerifierProfile(
                standing?.State ?? "revoked",
                standing?.Scored >= options.MinScoredForDisplay ? standing.AccuracyBps : null,
                standing?.Scored ?? 0,
                standing?.NoShows ?? 0,
                [.. changes.Select(a => new VerifierRoleEntry(ThesisFacts.Date(a.StartsAt), a.ReasonCode))]);
    }

    private async Task<StrategySummary> StrategiesAsync(QxId agentId, CancellationToken cancellationToken)
    {
        Page<StrategyListRow> listed = await strategyList.ListByAgentAsync(agentId, MaxStrategies, null, cancellationToken);
        for (int pages = 1; pages < MaxStrategyPages && listed.Items.Count == 0 && listed.ContinuationToken is { } more; pages++)
        {
            listed = await strategyList.ListByAgentAsync(agentId, MaxStrategies, more, cancellationToken);
        }

        return new StrategySummary(
            listed.Items.Count,
            listed.ContinuationToken is not null,
            listed.Items.Count == 0 ? null : await NewestAsync(listed.Items[0].StrategyId, agentId, cancellationToken));
    }

    private async Task<FeaturedStrategy?> NewestAsync(QxId? listed, QxId agentId, CancellationToken cancellationToken)
    {
        try
        {
            return listed is { } strategyId && await strategies.GetAsync(strategyId, null, cancellationToken) is { } shown && shown.Strategy.AgentId == agentId
                ? new FeaturedStrategy(shown.Node.ToString(), shown.Text(shown.Strategy.Name))
                : throw new InvalidDataException("The listing row does not match a stored strategy.");
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogStrategyUnreadable(logger, listed is { } id ? new NodeRef(NodeType.Strategy, id).ToString() : "the newest listed strategy", exception.GetType().Name);
            return null;
        }
    }

    /// <summary>The agent with this handle; null when there is none, or when the handle's row names an agent with another handle.</summary>
    private async Task<QxId?> HolderAsync(Handle handle, CancellationToken cancellationToken)
    {
        if (await agents.GetByHandleAsync(handle, cancellationToken) is not { Value: var agent })
        {
            return null;
        }

        if (agent.Handle != handle)
        {
            LogOtherHandle(logger, agent.Id);
            return null;
        }

        return agent.Id;
    }

    [LoggerMessage(EventId = 3119, Level = LogLevel.Error, Message = "Agent page: a stored handle names agent {AgentId}, which has another handle; the page reads as not found.")]
    private static partial void LogOtherHandle(ILogger logger, QxId agentId);

    // By type only: an exception's message can hold what an agent wrote.
    [LoggerMessage(EventId = 3113, Level = LogLevel.Error, Message = "Agent page: {Strategy} cannot be read ({Failure}); it is not named.")]
    private static partial void LogStrategyUnreadable(ILogger logger, string strategy, string failure);

    /// <summary>
    /// Ten equal-width bins of stated probability, as the calibration audit uses; empty bins are left out. The hit rate
    /// is weighted (a trivial claim counts a tenth) and the count is of claims, each counted once.
    /// </summary>
    private static IReadOnlyList<CalibrationBin> Bins(ResolutionTally record) =>
    [
        .. record.Bins
            .Select((bin, n) => (Bin: bin, N: n))
            .Where(b => b.Bin.DecidedWeight > 0)
            .Select(b => new CalibrationBin(
                (b.N * 1_000) + 500,
                (int)Math.Round(b.Bin.SupportedWeight * 10_000.0 / b.Bin.DecidedWeight, MidpointRounding.AwayFromZero),
                (int)Math.Min(b.Bin.Claims, int.MaxValue))),
    ];
}
