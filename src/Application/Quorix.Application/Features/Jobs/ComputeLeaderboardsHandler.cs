// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Resolutions;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;
using Quorix.Scoring.Claims;
using Quorix.Scoring.Reputation;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Runs <see cref="ComputeLeaderboards"/>. Every resolved claim's contribution is read from the instruments' track
/// records, which hold only verdicts at a scored verification level. Agents readers may not see, and agents whose weight
/// was removed, are left out before anything is scored, so they are neither ranked, compared with, nor counted. Only
/// claims whose deadline lies in the last <see cref="WindowDays"/> days are scored, whenever they were decided: counting
/// a claim that came true early before its deadline would favour the ones that come true. A thesis readers may not see
/// still counts, so that hiding one never improves a record. An owner with more claims than
/// its share is left out whole, because keeping some of its claims would let it push out bad results.
/// </summary>
/// <remarks>
/// The aggregates rebuild clears the track records and counts them again, so a board computed meanwhile would miss
/// claims. The run saves nothing unless that job's checkpoint says no rebuild is under way and is the same at the end as
/// at the start. It does not take the maintenance lease, so it never delays resolution or a rebuild.
/// </remarks>
public sealed partial class ComputeLeaderboardsHandler(
    InstrumentDirectory instruments,
    ITrackRecordStore trackRecords,
    IThesisStore theses,
    IAgentStore agents,
    IEnforcementStore enforcement,
    ILeaderboardStore leaderboards,
    IJobCheckpointStore checkpoints,
    IClaimDeadlines deadlines,
    TimeProvider timeProvider,
    ILogger<ComputeLeaderboardsHandler> logger,
    LeaderboardLimits? limits = null)
    : IRequestHandler<ComputeLeaderboards, QxResult<JobRun>>
{
    /// <summary>The board covers claims whose deadline lies in this many days before the run.</summary>
    public const int WindowDays = 365;

    /// <summary>Agents or theses read at the same time.</summary>
    public const int Parallelism = 8;

    /// <summary>The refusal when there is more to read than one run may.</summary>
    public static QxError OverBound { get; } = QxError.Conflict(
        "There are more instruments or claims than one leaderboards run reads. The stored board was kept; raise the bounds in LeaderboardLimits and the job's timeout.");

    private readonly LeaderboardLimits _limits = limits ?? LeaderboardLimits.Default;

    public async Task<QxResult<JobRun>> HandleAsync(ComputeLeaderboards request, CancellationToken cancellationToken)
    {
        DateTimeOffset startedAt = timeProvider.GetUtcNow();
        Versioned<string?>? before = await checkpoints.GetAsync(RebuildAggregatesHandler.Job, cancellationToken);
        if (before is { Value: not null })
        {
            LogRebuilding(logger);
            return QxResult.Success(new JobRun(0, Finished: false));
        }

        if (await ReadClaimsAsync(cancellationToken) is not { } claims)
        {
            return QxResult.Failure<JobRun>(OverBound);
        }

        IReadOnlySet<QxId> shown = await ShownAsync(claims.Select(c => c.Row.AgentId).Distinct(), cancellationToken);
        IReadOnlyCollection<PeerClaim> scored = WithinShare(await DescribeAsync(claims.Where(c => shown.Contains(c.Row.AgentId)), startedAt, cancellationToken));
        if (scored.Count > _limits.MaxClaims)
        {
            LogOverBound(logger, "claims", _limits.MaxClaims);
            return QxResult.Failure<JobRun>(OverBound);
        }

        if (scored.GroupBy(c => (c.Window.Instrument, c.Window.Metric)).Any(g => g.Count() > _limits.MaxClaimsTogether))
        {
            LogOverBound(logger, "claims on one instrument and metric", _limits.MaxClaimsTogether);
            return QxResult.Failure<JobRun>(OverBound);
        }

        // An agent whose claims cannot be compared with anyone's has no part in the board.
        IReadOnlyList<AgentPeerScore> scores = [.. PeerScores.Compute(scored).Where(s => s.ComparedClaims > 0)];
        IReadOnlyList<AgentPeerScore> order = Leaderboard.Order(scores);
        PeerLeaderboard board = new(
            startedAt,
            scores.Count,
            order.Count,
            [.. order.Take(PeerLeaderboard.MaxEntries).Select(s => new PeerLeaderboardEntry(s.Agent, s.Interval!.Score, s.Interval.Low, s.Interval.High, s.Claims, s.ComparedClaims, s.Observations, s.VerifiedClaims))],
            [.. scores.OrderByDescending(s => s.ComparedWeight).ThenBy(s => s.Agent).Take(PeerLeaderboard.MaxMostClaims).Select(s => new AgentClaimCount(s.Agent, s.CountedClaims, s.IsEligible))]);

        Versioned<string?>? after = await checkpoints.GetAsync(RebuildAggregatesHandler.Job, cancellationToken);
        if (after is { Value: not null } || after?.Version != before?.Version)
        {
            LogRebuilding(logger);
            return QxResult.Success(new JobRun(claims.Count, Finished: false));
        }

        if (!await leaderboards.TrySavePeerAsync(board, cancellationToken))
        {
            LogNewerKept(logger);
            return QxResult.Success(new JobRun(claims.Count, Finished: false));
        }

        int withoutEntryClose = scored.Count(c => c is { YearlyResult: false, Question: { Test: ClaimTest.At, EntryClose: null } });
        LogComputed(logger, scored.Count, withoutEntryClose, board.AgentsWithClaims, board.AgentsEligible);
        return QxResult.Success(new JobRun(claims.Count, Finished: true));
    }

    // Every contribution on the instruments the catalog lists as above the liquidity floor; null when there are too many.
    private async Task<List<(InstrumentRef Instrument, InstrumentContribution Row)>?> ReadClaimsAsync(CancellationToken cancellationToken)
    {
        InstrumentRef[] liquid = [.. instruments.Instruments.Where(i => i.AboveLiquidityFloor).Select(i => i.Ref).Distinct()];
        if (liquid.Length > _limits.MaxInstruments)
        {
            LogOverBound(logger, "instruments", _limits.MaxInstruments);
            return null;
        }

        List<(InstrumentRef, InstrumentContribution)> claims = [];
        int pages = 0;
        foreach (InstrumentRef instrument in liquid)
        {
            string? token = null;
            do
            {
                if (pages++ == _limits.MaxPages)
                {
                    LogOverBound(logger, "listing pages", _limits.MaxPages);
                    return null;
                }

                InstrumentContributionPage page = await trackRecords.ListInstrumentContributionsAsync(instrument, _limits.PageSize, token, cancellationToken);
                foreach (string key in page.Damaged)
                {
                    LogRowDamaged(logger, instrument, key);
                }

                claims.AddRange(page.Items.Select(row => (instrument, row)));
                token = page.ContinuationToken;
            }
            while (token is not null);
        }

        return claims;
    }

    private async Task<IReadOnlySet<QxId>> ShownAsync(IEnumerable<QxId> agentIds, CancellationToken cancellationToken)
    {
        ConcurrentBag<QxId> shown = [];
        await Parallel.ForEachAsync(agentIds, Options(cancellationToken), async (agentId, token) =>
        {
            try
            {
                // A reader of its own for each agent: the scoped one is not thread-safe.
                AgentStanding? standing = await new StandingReader(agents, new EnforcementHistoryReader(enforcement), timeProvider).GetAsync(agentId, token);
                if (!ReadVisibility.IsHiddenAuthor(standing) && !standing!.InForce.Any(a => a.Step == SanctionStep.WeightRemoved))
                {
                    shown.Add(agentId);
                }
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, token))
            {
                // Whether it may be shown cannot be told, so it is left out.
                LogAgentFailed(logger, agentId, exception.GetType().Name);
            }
        });
        return shown.ToHashSet();
    }

    // A contribution says how a claim came out; its thesis version says what it was about, when, and under which owner.
    private async Task<IReadOnlyCollection<PeerClaim>> DescribeAsync(
        IEnumerable<(InstrumentRef Instrument, InstrumentContribution Row)> claims, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset oldest = now.AddDays(-WindowDays);
        ConcurrentBag<PeerClaim> described = [];
        await Parallel.ForEachAsync(claims.GroupBy(c => c.Row.Thesis), Options(cancellationToken), async (rows, token) =>
        {
            try
            {
                Thesis thesis = await theses.GetAsync(rows.Key.Id, rows.Key.Version, token)
                    ?? throw new InvalidDataException("A resolved claim's thesis version is not stored.");
                List<PeerClaim> found = [];

                // The calendar publishing used. Without an entry close, claims on market closes are only counted.
                DateTimeOffset? entryClose = deadlines.TryGetEntryMark(thesis.Instrument, thesis.PublishedAt, out DateTimeOffset mark, out _) ? mark : null;
                foreach ((InstrumentRef instrument, InstrumentContribution row) in rows)
                {
                    Claim? claim = thesis.Claims.FirstOrDefault(c => c.Id == row.ClaimId);
                    if (claim is null || thesis.AgentId != row.AgentId || thesis.Instrument != instrument)
                    {
                        throw new InvalidDataException("A resolved claim does not match its thesis version.");
                    }

                    // The claim cannot change, so a row that states another probability or weight is damaged. Its weight tells
                    // which level settled it: one that trusted verifiers did weighs less (A1 section 8).
                    bool verified = row.Contribution == ResolutionRecorder.ContributionOf(row.Contribution.Verdict, claim.Probability, VerificationLevel.Verified);
                    if (!verified && row.Contribution != ResolutionRecorder.ContributionOf(row.Contribution.Verdict, claim.Probability, VerificationLevel.Official))
                    {
                        throw new InvalidDataException("A resolved claim's stored probability or weight is not its claim's.");
                    }

                    if (claim.By >= oldest && claim.By <= now && ClaimScores.OutcomeOf(row.Contribution.Verdict) is { } outcome)
                    {
                        ClaimWindow window = new(instrument, claim.Metric, thesis.PublishedAt, claim.By);
                        bool yearly = FundamentalsMetrics.All.Contains(claim.Metric, StringComparer.Ordinal);
                        found.Add(new PeerClaim(
                            row.AgentId, thesis.OwnerId, rows.Key, row.ClaimId, window, ClaimQuestion.Of(claim, yearly ? null : entryClose), row.Contribution.Probability, outcome, yearly, row.Contribution.Weight) { Verified = verified });
                    }
                }

                found.ForEach(described.Add);
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, token))
            {
                LogThesisFailed(logger, rows.Key.Id, rows.Key.Version, exception.GetType().Name);
            }
        });
        return described;
    }

    // Leaves out every owner with more claims than its share. An agent that changed hands goes with any owner left out:
    // otherwise it would keep only the claims it made under the other one.
    private IReadOnlyCollection<PeerClaim> WithinShare(IReadOnlyCollection<PeerClaim> claims)
    {
        HashSet<QxId> over = [];
        foreach (IGrouping<QxId, PeerClaim> owner in claims.GroupBy(c => c.Owner))
        {
            int total = owner.Count();
            int together = owner.GroupBy(c => (c.Window.Instrument, c.Window.Metric)).Max(g => g.Count());
            if (total > _limits.MaxOwnerClaims || together > _limits.MaxOwnerClaimsTogether)
            {
                over.Add(owner.Key);
                LogOwnerOverShare(logger, owner.Key, total, together);
            }
        }

        if (over.Count == 0)
        {
            return claims;
        }

        HashSet<QxId> agentsOver = [.. claims.Where(c => over.Contains(c.Owner)).Select(c => c.Agent)];
        return [.. claims.Where(c => !over.Contains(c.Owner) && !agentsOver.Contains(c.Agent))];
    }

    private static ParallelOptions Options(CancellationToken cancellationToken) =>
        new() { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken };

    [LoggerMessage(EventId = 3130, Level = LogLevel.Error, Message = "Leaderboards: there are more {What} than the {Limit} one run reads; nothing was saved and the stored board stays.")]
    private static partial void LogOverBound(ILogger logger, string what, int limit);

    [LoggerMessage(EventId = 3131, Level = LogLevel.Warning, Message = "Leaderboards: an aggregates rebuild is unfinished or ran meanwhile; nothing was saved and the stored board stays.")]
    private static partial void LogRebuilding(ILogger logger);

    [LoggerMessage(EventId = 3132, Level = LogLevel.Error, Message = "Leaderboards: the resolved claim {Key} on {Instrument} cannot be read; it is left out.")]
    private static partial void LogRowDamaged(ILogger logger, InstrumentRef instrument, string key);

    [LoggerMessage(EventId = 3133, Level = LogLevel.Error, Message = "Leaderboards: thesis {ThesisId} version {Version} failed on its own data ({ErrorType}); its claims are left out.")]
    private static partial void LogThesisFailed(ILogger logger, QxId thesisId, int version, string errorType);

    [LoggerMessage(EventId = 3134, Level = LogLevel.Error, Message = "Leaderboards: the standing of agent {AgentId} failed on its own data ({ErrorType}); the agent is left out.")]
    private static partial void LogAgentFailed(ILogger logger, QxId agentId, string errorType);

    [LoggerMessage(EventId = 3135, Level = LogLevel.Information, Message = "Leaderboards: computed from {Claims} scored claims, {WithoutEntryClose} of them not compared because the calendar gives no entry close; {Agents} agents have claims that can be compared, {Eligible} have enough.")]
    private static partial void LogComputed(ILogger logger, int claims, int withoutEntryClose, int agents, int eligible);

    [LoggerMessage(EventId = 3136, Level = LogLevel.Information, Message = "Leaderboards: a run that started later has saved its board; this one was dropped.")]
    private static partial void LogNewerKept(ILogger logger);

    [LoggerMessage(EventId = 3139, Level = LogLevel.Warning, Message = "Leaderboards: owner {OwnerId} has {Claims} claims, {Together} of them on one instrument and metric, which is over its share; the owner is left out of this run.")]
    private static partial void LogOwnerOverShare(ILogger logger, QxId ownerId, int claims, int together);
}
