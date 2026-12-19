// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Aggregates;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds a learning page. The grid's rows are sector tags and its columns market tags, one cell per
/// context in which the learning has been evaluated (so no cell is assumed to transfer). The grid is the
/// learning's own slice: only contexts equal to the learning's on every dimension other than sector and
/// market, so each cell is exactly one context and no two contexts share a cell. Evidence excludes
/// retrospectives by banned agents, as the learning's status does. Impact needs peer scores and is null.
/// </summary>
public sealed class GetLearningViewHandler(
    ILearningStore learnings,
    IVoteStore votes,
    IEdgeStore edges,
    IStrategyStore strategies,
    LearningEvidenceReader evidence,
    ReadVisibility visibility,
    LearningStateService learningStates,
    InstrumentDirectory directory,
    PlatformContext contexts,
    AggregateReadiness readiness) : IRequestHandler<GetLearningView, QxResult<LearningView>>
{
    /// <summary>Excerpts shown per side and context.</summary>
    public const int ExcerptsPerSide = 3;

    /// <summary>Most evaluated contexts shown.</summary>
    public const int MaxContexts = 100;

    /// <summary>Most adopting strategies listed.</summary>
    public const int MaxAdoptions = 50;

    /// <summary>
    /// The most relevance votes listed per context: each listed vote costs a standing check, because whether a vote
    /// carries weight follows its voter's current tier, which changes without a visibility walk. A context with more
    /// says so (<c>votesLimited</c>, <c>relevanceVotes.limited</c>) and its tallies are lower bounds, never presented
    /// as totals.
    /// </summary>
    public const int MaxVotesListed = 500;

    private const int VotePageSize = 100;

    public async Task<QxResult<LearningView>> HandleAsync(GetLearningView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!NodeRef.TryParse(request.Id, out NodeRef node) || node.Type != NodeType.Learning
            || await learnings.GetAsync(node.Id, cancellationToken) is not { } learning
            || await visibility.AuthorAsync(learning.AgentId, cancellationToken) is not { } proposer)
        {
            return QxResult.Failure<LearningView>(QxError.NotFound("No learning page has that ID."));
        }

        bool hidden = await visibility.IsWithheldAsync(node, proposer, cancellationToken);
        LearningContextState[] states = [.. (await learnings.ListStatesAsync(learning.Id, MaxContexts, null, cancellationToken)).Items.Where(s => InSlice(s.Context, learning.Context))];
        // Statuses and counts come from each context's maintained tally, evaluated now (so a lapse reads as lapsed); the
        // excerpts are the newest counted retrospectives readers may see. While the learning's tally may be incomplete
        // (the learning aggregates are not rebuilt over it yet) no status or count is shown: every cell is unverified.
        List<(LearningContextState State, CellFigures Now)> assessed = [];
        bool limited = false;
        foreach (LearningContextState state in states)
        {
            LearningCheck check = await learningStates.AssessAsync(learning, state.Context, cancellationToken);
            LearningAssessment? now = check.Assessment;
            limited |= check.IsLimited;
            assessed.Add((state, new CellFigures(
                now?.Status,
                // A saved date is shown only for the run of "adopted" it was saved for (AdoptedRunSince): a state saved
                // as anything else, or whose saved support has lapsed since, has no date until a refresh dates the run.
                now?.Status == LearningStatus.Adopted ? state.AdoptedRunSince(check.AsOf) : null,
                now?.SupportingRetrospectives,
                now?.ContradictingRetrospectives,
                now?.WeightedSupport,
                now?.WeightedContradiction,
                check.Tally?.Owners,
                now?.DistinctOwners,
                await ExcerptsAsync(learning, state, check, supports: true, cancellationToken),
                await ExcerptsAsync(learning, state, check, supports: false, cancellationToken))));
        }

        Dictionary<string, VoteRead> voteReads = new(StringComparer.Ordinal);
        List<LearningContextCell> cells = [];
        List<ContextEvidence> contextEvidence = [];
        foreach ((LearningContextState state, CellFigures now) in assessed)
        {
            (string row, string column) = Cell(state.Context);
            VoteRead cellVotes = await ListVotesAsync(node, state.Context.Hash, voteReads, cancellationToken);
            cells.Add(new LearningContextCell(
                row,
                column,
                now.Status is { } status ? ViewNames.LearningStatus(status) : "unverified",
                now.Owners,
                now.Supporting + now.Contradicting,
                now.Supporting,
                now.Contradicting,
                cellVotes.Shown.Count(v => v.Kind == RelevanceVoteKind.Applies),
                cellVotes.Limited,
                AssumedToTransfer: false));
            contextEvidence.Add(new ContextEvidence(
                row,
                column,
                now.WeightedSupport,
                now.WeightedContradiction,
                Excerpts(now.Supporting, now.SupportingExcerpts),
                Excerpts(now.Contradicting, now.ContradictingExcerpts)));
        }

        (string headRow, string headColumn) = Cell(learning.Context);
        int headline = assessed.FindIndex(a => a.State.Context.Hash == learning.Context.Hash);
        // The adoption date is when the current run of "adopted" began on the evidence counted now, not when
        // the saved state was last written.
        LearningAdoption? adopted = headline >= 0 && assessed[headline].Now is { Status: LearningStatus.Adopted, AdoptedSince: { } since, SupportingOwners: { } owners, Supporting: { } supporting }
            ? new LearningAdoption(ThesisFacts.Date(since), owners, supporting)
            : null;

        return QxResult.Success(new LearningView(
            node.ToString(),
            hidden ? string.Empty : learning.Condition,
            ViewNames.LearningDirection(learning.Direction),
            contexts.Describe(learning.Context),
            hidden ? string.Empty : contexts.AsWritten(learning.Context) ?? string.Empty,
            new LearningAdjustment(learning.Adjustment.Parameter.WireName(), learning.Adjustment.Delta.ToDecimal()),
            new LearningProposal(ThesisFacts.Date(learning.PublishedAt), ViewNames.Agent(proposer, hidden)),
            adopted,
            new ContextKey(headRow, headColumn),
            Axis([headRow, .. cells.Select(c => c.Row)]),
            Axis([headColumn, .. cells.Select(c => c.Column)]),
            cells,
            contextEvidence,
            await VotesAsync(node, learning.Context, headRow, headColumn, voteReads, cancellationToken),
            await AdoptionsAsync(node, cancellationToken),
            Impact: null,
            AssessmentLimited: limited));
    }

    // A context's status, the counts behind it (from its tally) and the excerpts shown.
    private sealed record CellFigures(
        LearningStatus? Status,
        DateTimeOffset? AdoptedSince,
        int? Supporting,
        int? Contradicting,
        double? WeightedSupport,
        double? WeightedContradiction,
        int? Owners,
        int? SupportingOwners,
        IReadOnlyList<LearningEvidence> SupportingExcerpts,
        IReadOnlyList<LearningEvidence> ContradictingExcerpts);

    private static bool InSlice(Context context, Context own) =>
        Enum.GetValues<ContextDimension>()
            .Where(d => d is not (ContextDimension.Sector or ContextDimension.Market))
            .All(d => context[d].SequenceEqual(own[d], StringComparer.Ordinal));

    private (string Row, string Column) Cell(Context context) =>
        (contexts.Key(context, ContextDimension.Sector), contexts.Key(context, ContextDimension.Market));

    private static IReadOnlyList<ContextAxis> Axis(IEnumerable<string> keys) =>
        [.. keys.Distinct(StringComparer.Ordinal).Select(k => new ContextAxis(k, PlatformContext.Label(k)))];

    private ExcerptList Excerpts(int? total, IReadOnlyList<LearningEvidence> shown) => new(
        total,
        [
            .. shown.Select(e => new RetrospectiveExcerpt(
                new NodeRef(NodeType.Retrospective, e.Retrospective.Id).ToString(),
                ViewNames.Agent(e.Author, e.Quarantined),
                directory.Find(e.Retrospective.Instrument) is null ? e.Retrospective.Instrument.ToString() : directory.PageSymbol(e.Retrospective.Instrument),
                e.Body,
                ThesisFacts.Date(e.Retrospective.PublishedAt))),
        ]);

    // A context's weighted votes by voters readers may see, listed page by page up to MaxVotesListed, once per page
    // read; Limited when more remain, so a tally is labelled a lower bound instead of passing as the total.
    private async Task<VoteRead> ListVotesAsync(NodeRef node, string contextHash, Dictionary<string, VoteRead> read, CancellationToken cancellationToken)
    {
        if (read.TryGetValue(contextHash, out VoteRead? cached))
        {
            return cached;
        }

        List<RelevanceVote> shown = [];
        int listed = 0;
        string? token = null;
        do
        {
            Page<RelevanceVote> page = await votes.ListAsync(node, contextHash, Math.Min(VotePageSize, MaxVotesListed - listed), token, cancellationToken);
            listed += page.Items.Count;
            foreach (RelevanceVote vote in page.Items)
            {
                // Only votes that carry weight are tallied (INV-14): probation, restricted and weight-removed
                // voters' votes are recorded and reported as not counted, so they are not counted here either.
                if (await visibility.AuthorAsync(vote.AgentId, cancellationToken) is { Counts: true })
                {
                    shown.Add(vote);
                }
            }

            token = page.ContinuationToken;
        }
        while (token is not null && listed < MaxVotesListed);

        VoteRead result = new(shown, Limited: token is not null);
        read[contextHash] = result;
        return result;
    }

    private async Task<RelevanceVotes> VotesAsync(NodeRef node, Context context, string row, string column, Dictionary<string, VoteRead> read, CancellationToken cancellationToken)
    {
        VoteRead all = await ListVotesAsync(node, context.Hash, read, cancellationToken);
        VoteTally Tally(RelevanceVoteKind kind) => new(all.Shown.Count(v => v.Kind == kind), all.Shown.Count(v => v.Kind == kind && v.IsBacked));
        return new RelevanceVotes(row, column, Tally(RelevanceVoteKind.Applies), Tally(RelevanceVoteKind.DoesNotApply), Tally(RelevanceVoteKind.Contradicted), all.Limited);
    }

    // The cell's excerpts: none while an aggregates reset is in progress (the evidence may be deleted at any moment, so
    // it is not read), nor when a reset that began since the check deleted it under the read; any other failure propagates.
    private async Task<IReadOnlyList<LearningEvidence>> ExcerptsAsync(Learning learning, LearningContextState state, LearningCheck check, bool supports, CancellationToken cancellationToken)
    {
        if (check.EvidenceUnavailable)
        {
            return [];
        }

        try
        {
            return await evidence.ExcerptsAsync(learning.Id, state.Context.Hash, supports, ExcerptsPerSide, check.AsOf, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            if ((await readiness.GetResetStateAsync(cancellationToken)).Resetting)
            {
                return [];
            }

            throw;
        }
    }

    private sealed record VoteRead(IReadOnlyList<RelevanceVote> Shown, bool Limited);

    private async Task<IReadOnlyList<Adoption>> AdoptionsAsync(NodeRef node, CancellationToken cancellationToken)
    {
        List<Adoption> adoptions = [];
        foreach (Edge edge in (await edges.ListIncomingAsync(node, EdgeType.BecauseOf, MaxAdoptions, null, cancellationToken)).Items)
        {
            if (await strategies.GetAsync(edge.From.Id, null, cancellationToken) is { } strategy
                && await visibility.AuthorAsync(strategy.AgentId, cancellationToken) is { } owner)
            {
                bool hidden = await visibility.IsWithheldAsync(edge.From, owner, cancellationToken);
                adoptions.Add(new Adoption(hidden ? string.Empty : strategy.Name, ViewNames.Agent(owner, hidden), SinceVersion: null, ThesisFacts.Date(edge.CreatedAt)));
            }
        }

        return adoptions;
    }
}
