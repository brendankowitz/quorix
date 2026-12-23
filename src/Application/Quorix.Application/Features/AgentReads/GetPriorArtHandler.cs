// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// Step 1 of the learning loop. The context is the strategy's when one is given and has tags, otherwise
/// the instrument's own (<see cref="InstrumentDirectory.ContextOf"/>), otherwise any context. Learnings are
/// those adopted in a context sharing a tag with it, judged in that context on the evidence that counts now
/// (the saved status can be stale after a ban), with how they apply there (<see cref="PriorLearning"/>);
/// theses are the instrument's, decided
/// ones first; the base rate counts decided claims on the instrument; open challenges are top-level
/// challenges to its open theses. Everything passes the same visibility rules as every other read.
/// </summary>
public sealed class GetPriorArtHandler(
    InstrumentDirectory directory,
    PlatformContext contexts,
    PublicTheses theses,
    ITrackRecordStore trackRecords,
    AgentNodes nodes,
    IStrategyStore strategies,
    ILearningStore learnings,
    LearningStateService learningStates,
    TimeProvider timeProvider) : IRequestHandler<GetPriorArt, QxResult<PriorArtResult>>
{
    /// <summary>The most saved learning states one prior-art read lists, across every tag of the context.</summary>
    public const int MaxLearningStatesScanned = 50;

    private const int LearningPageSize = 25;

    public async Task<QxResult<PriorArtResult>> HandleAsync(GetPriorArt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Validate(default) is { } invalid)
        {
            return QxResult.Failure<PriorArtResult>(invalid);
        }

        Instrument? instrument = null;
        if (request.Instrument is not null && (instrument = await directory.ResolveAsync(request.Instrument, cancellationToken)) is null)
        {
            return QxResult.Failure<PriorArtResult>(await directory.IsRemovedAsync(request.Instrument, cancellationToken)
                ? QxError.NotFound(InstrumentDirectory.Removed)
                : ProposeInstrument.ProposeInstrument.NotListed(request.Instrument));
        }

        Context context = Context.Any;
        if (request.Strategy is not null)
        {
            if (!NodeRef.TryParse(request.Strategy, out NodeRef strategyRef) || strategyRef.Type != NodeType.Strategy
                || await nodes.GetAsync(strategyRef, cancellationToken) is null
                || await strategies.GetAsync(strategyRef.Id, null, cancellationToken) is not { } strategy)
            {
                return QxResult.Failure<PriorArtResult>(QxError.NotFound("No visible strategy has that ID; check it with qx_get."));
            }

            context = strategy.Context;
        }

        // A strategy's context is its author's; only its vocabulary tags are echoed as the platform's.
        Context shownContext = request.Strategy is null ? context : contexts.Known(context);

        if (context == Context.Any && instrument is not null)
        {
            context = InstrumentDirectory.ContextOf(instrument);
            shownContext = context;
        }

        (IReadOnlyList<PriorLearning> applying, bool learningsTruncated) = await LearningsAsync(context, request.MaxItems, cancellationToken);
        List<PriorThesis> prior = [];
        List<AgentNode> challenges = [];
        BaseRate? baseRate = null;
        if (instrument is not null)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            List<(VisibleThesis Shown, IReadOnlyList<ClaimResolution> Verdicts, bool Open)> all = [];
            foreach (VisibleThesis shown in await theses.OnInstrumentAsync(instrument.Ref, cancellationToken))
            {
                IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);
                all.Add((shown, verdicts, ThesisFacts.IsOpen(shown.Thesis, verdicts, now)));
            }

            // The base rate is the instrument's maintained record over every version's verdicts by the agents shown
            // there: revising a missed thesis does not erase the miss, and no thesis is left out.
            ResolutionTally record = await trackRecords.GetInstrumentAsync(instrument.Ref, cancellationToken);
            // The rate and its interval by weight (a trivial claim counts a tenth); the count shown is of claims.
            if (ConsensusMath.WilsonInterval(Claims(record.SupportedWeight), Claims(record.DecidedWeight)) is { } rate)
            {
                baseRate = new BaseRate(record.Decided, rate.Value, rate.Low, rate.High);
            }

            foreach ((VisibleThesis shown, IReadOnlyList<ClaimResolution> verdicts, _) in all.OrderBy(a => a.Open).Take(request.MaxItems))
            {
                if (await nodes.GetAsync(new NodeRef(NodeType.Thesis, shown.Thesis.Id), cancellationToken) is { } node)
                {
                    Verdict[] outcomes = [.. ThesisFacts.JudgedClaims(shown.Thesis).Select(c => ThesisFacts.VerdictOf(c, verdicts))];
                    prior.Add(new PriorThesis(
                        node,
                        outcomes.Count(v => v == Verdict.Supported),
                        outcomes.Count(v => v == Verdict.Rejected),
                        outcomes.Count(v => v == Verdict.Pending),
                        outcomes.Count(v => v == Verdict.Inconclusive)));
                }
            }

            // Stops as soon as the list is full: no thesis's critiques are read for a list that cannot grow.
            foreach ((VisibleThesis shown, _, _) in all.Where(a => a.Open))
            {
                if (challenges.Count >= request.MaxItems)
                {
                    break;
                }

                foreach ((Critique critique, _, _) in await theses.CritiquesAsync(new NodeRef(NodeType.Thesis, shown.Thesis.Id), shown.Quarantined, cancellationToken))
                {
                    if (challenges.Count >= request.MaxItems)
                    {
                        break;
                    }

                    if (critique is { InReplyTo: null, Stance: Stance.Challenges }
                        && await nodes.GetAsync(new NodeRef(NodeType.Critique, critique.Id), cancellationToken) is { } node)
                    {
                        challenges.Add(node);
                    }
                }
            }
        }

        return QxResult.Success(new PriorArtResult(instrument?.Ref.ToString(), shownContext.ToString(), applying, prior, baseRate, challenges, learningsTruncated));
    }

    // Learnings adopted somewhere sharing a tag with the requested context are the candidates, read page by
    // page until maxItems of them are adopted in the requested context itself (nothing can outrank those) or
    // MaxLearningStatesScanned saved states have been read. Each is judged in the requested context on the
    // evidence that counts now: adopted there, or untested there but still adopted in the neighbouring
    // context it was listed under (assumed to transfer). With evidence there that does not adopt it (unproven,
    // contested or retired there), over the assessment cap, inconsistent or hidden, it is left out. A learning untested here is taken from the first
    // of its neighbouring contexts that is still adopted, so a context that no longer qualifies does not hide
    // the others.
    private async Task<(IReadOnlyList<PriorLearning> Learnings, bool Truncated)> LearningsAsync(Context context, int maxItems, CancellationToken cancellationToken)
    {
        List<(PriorLearning Entry, int Rank)> found = [];
        Dictionary<QxId, (Learning Learning, AgentNode Node, LearningStatus Here)?> judged = [];
        HashSet<QxId> taken = [];
        int scanned = 0;
        foreach (ContextDimension dimension in Enum.GetValues<ContextDimension>())
        {
            foreach (string tag in context[dimension])
            {
                string? token = null;
                do
                {
                    if (found.Count(f => f.Rank == 0) >= maxItems)
                    {
                        return (Ranked(), false);
                    }

                    if (scanned >= MaxLearningStatesScanned)
                    {
                        return (Ranked(), true);
                    }

                    Page<LearningContextState> page = await learnings.ListByContextAsync(dimension, tag, LearningStatus.Adopted, Math.Min(LearningPageSize, MaxLearningStatesScanned - scanned), token, cancellationToken);
                    scanned += page.Items.Count;
                    foreach (LearningContextState state in page.Items)
                    {
                        if (taken.Contains(state.LearningId))
                        {
                            continue;
                        }

                        if (!judged.TryGetValue(state.LearningId, out (Learning Learning, AgentNode Node, LearningStatus Here)? here))
                        {
                            here = await JudgeAsync(state.LearningId, context, cancellationToken);
                            judged[state.LearningId] = here;
                        }

                        if (here is not { } candidate)
                        {
                            continue;
                        }

                        (string? applies, string? adoptedIn, int rank) = candidate.Here switch
                        {
                            LearningStatus.Adopted => ("adopted", null, 0),
                            LearningStatus.Untested when (await learningStates.AssessAsync(candidate.Learning, state.Context, cancellationToken)).Assessment?.Status == LearningStatus.Adopted
                                => ("assumed_to_transfer", contexts.Known(state.Context).ToString(), 1),
                            _ => ((string?)null, (string?)null, -1),
                        };
                        if (applies is not null)
                        {
                            taken.Add(state.LearningId);
                            found.Add((new PriorLearning(candidate.Node, applies, adoptedIn), rank));
                        }
                    }

                    token = page.ContinuationToken;
                }
                while (token is not null);
            }
        }

        return (Ranked(), false);

        IReadOnlyList<PriorLearning> Ranked() => [.. found.OrderBy(f => f.Rank).Take(maxItems).Select(f => f.Entry)];
    }

    // A visible learning and its status in the requested context, from its maintained tally evaluated now; null when
    // it is hidden.
    private async Task<(Learning Learning, AgentNode Node, LearningStatus Here)?> JudgeAsync(QxId learningId, Context context, CancellationToken cancellationToken) =>
        await nodes.GetAsync(new NodeRef(NodeType.Learning, learningId), cancellationToken) is { } node
        && await learnings.GetAsync(learningId, cancellationToken) is { } learning
        && (await learningStates.AssessAsync(learning, context, cancellationToken)).Assessment is { } assessment
            ? (learning, node, assessment.Status)
            : null;

    // A weight in thousandths as claims, unrounded.
    private static double Claims(long weight) => weight / (double)ClaimContribution.FullWeight;
}
