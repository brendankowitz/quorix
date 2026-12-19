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
/// those adopted in a context sharing a tag with it and still adopted on the evidence that counts now (the
/// saved status can be stale after a ban); theses are the instrument's, decided
/// ones first; the base rate counts decided claims on the instrument; open challenges are top-level
/// challenges to its open theses. Everything passes the same visibility rules as every other read.
/// </summary>
public sealed class GetPriorArtHandler(
    InstrumentDirectory directory,
    PlatformContext contexts,
    PublicTheses theses,
    AgentNodes nodes,
    IStrategyStore strategies,
    ILearningStore learnings,
    LearningStateService learningStates,
    TimeProvider timeProvider) : IRequestHandler<GetPriorArt, QxResult<PriorArtResult>>
{
    public async Task<QxResult<PriorArtResult>> HandleAsync(GetPriorArt request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxItems is < 1 or > GetPriorArt.MaxMaxItems)
        {
            return QxResult.Failure<PriorArtResult>(QxError.Invalid("max_items", $"Use 1 to {GetPriorArt.MaxMaxItems}."));
        }

        if (request.Instrument is null && request.Strategy is null)
        {
            return QxResult.Failure<PriorArtResult>(QxError.Invalid("instrument", "Name an instrument (MARKET:SYMBOL), a strategy ID, or both."));
        }

        Instrument? instrument = null;
        if (request.Instrument is not null && (instrument = directory.Resolve(request.Instrument)) is null)
        {
            return QxResult.Failure<PriorArtResult>(QxError.NotFound("No instrument in the catalog matches; use MARKET:SYMBOL from qx_markets."));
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

        IReadOnlyList<AgentNode> adopted = await AdoptedLearningsAsync(context, request.MaxItems, cancellationToken);
        List<PriorThesis> prior = [];
        List<AgentNode> challenges = [];
        BaseRate? baseRate = null;
        if (instrument is not null)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            int supported = 0, decided = 0;
            List<(VisibleThesis Shown, IReadOnlyList<ClaimResolution> Verdicts, bool Open)> all = [];
            foreach (VisibleThesis shown in await theses.OnInstrumentAsync(instrument.Ref, cancellationToken))
            {
                IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);

                // The base rate counts every version's verdicts; revising a missed thesis must not erase the miss.
                IReadOnlyList<ResolvedClaim> history = await theses.HistoryAsync(shown.Thesis, cancellationToken);
                supported += history.Count(h => h.Resolution.Verdict == Verdict.Supported);
                decided += history.Count(h => h.Resolution.Verdict is Verdict.Supported or Verdict.Rejected);
                all.Add((shown, verdicts, ThesisFacts.IsOpen(shown.Thesis, verdicts, now)));
            }

            if (ConsensusMath.WilsonInterval(supported, decided) is { } rate)
            {
                baseRate = new BaseRate(decided, rate.Value, rate.Low, rate.High);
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

                foreach ((Critique critique, _, _) in await theses.CritiquesAsync(new NodeRef(NodeType.Thesis, shown.Thesis.Id), cancellationToken))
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

        return QxResult.Success(new PriorArtResult(instrument?.Ref.ToString(), shownContext.ToString(), adopted, prior, baseRate, challenges));
    }

    private async Task<IReadOnlyList<AgentNode>> AdoptedLearningsAsync(Context context, int maxItems, CancellationToken cancellationToken)
    {
        List<AgentNode> found = [];
        HashSet<QxId> seen = [];
        foreach (ContextDimension dimension in Enum.GetValues<ContextDimension>())
        {
            foreach (string tag in context[dimension])
            {
                Page<LearningContextState> page = await learnings.ListByContextAsync(dimension, tag, LearningStatus.Adopted, maxItems, null, cancellationToken);
                foreach (LearningContextState state in page.Items)
                {
                    if (found.Count >= maxItems)
                    {
                        return found;
                    }

                    // A learning is taken once, from the first of its saved adopted contexts that is still
                    // adopted on current evidence; a context that no longer qualifies does not hide the others.
                    if (!seen.Contains(state.LearningId)
                        && await nodes.GetAsync(new NodeRef(NodeType.Learning, state.LearningId), cancellationToken) is { } node
                        && await learnings.GetAsync(state.LearningId, cancellationToken) is { } learning
                        && (await learningStates.AssessAsync(learning, state.Context, cancellationToken)).Assessment?.Status == LearningStatus.Adopted)
                    {
                        seen.Add(state.LearningId);
                        found.Add(node);
                    }
                }
            }
        }

        return found;
    }
}
