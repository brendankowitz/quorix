// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Visibility;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Writes;

/// <summary>
/// The projections each node type needs after its home write: graph edges and the resolution schedule.
/// Everything here is derived from the stored node (and, for a kill criterion's daily looks, which sources are enabled)
/// and is idempotent, so the API and a replaying worker can both run it. Edge times are the node's acceptance time, so
/// replays write identical edges.
/// </summary>
public sealed class Projector(IEdgeStore edges, IDueClaimStore due, ListingReconciler listings, ILearningListStore learningList, IStrategyListStore strategyList, MarketRegistry markets)
{
    public async Task ProjectThesisAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        NodeRef node = new(NodeType.Thesis, thesis.Id);
        await edges.AddAsync(new Edge(EdgeType.Applies, node, new NodeRef(NodeType.Strategy, thesis.Strategy.Id), thesis.PublishedAt, null), cancellationToken);
        bool bindRequested = false;
        foreach (Claim claim in thesis.Claims)
        {
            await edges.AddAsync(new Edge(EdgeType.Asserts, node, new NodeRef(NodeType.Claim, claim.Id), thesis.PublishedAt, null), cancellationToken);

            // Text claims go to a jury, not the resolver. The Due day is the one whose end is the first at or after the
            // claim's deadline, so the job, which reads only days that are over, reads it once it is due.
            if (!claim.IsText)
            {
                await due.AddAsync(new DueClaim(thesis.Instrument.Market, DueClaim.DayEnding(claim.By), claim.Id, thesis.Ref, claim.By), cancellationToken);

                // A touch kill criterion takes effect when met (spec: touch is met at any close before the deadline;
                // a met kill criterion owes a retrospective), so one an enabled price source covers is also looked at
                // daily before its deadline: first on the day after acceptance, once the entry close can be in. One no
                // source covers now is decided at its deadline only, where every close since entry still counts.
                DateOnly accepted = DateOnly.FromDateTime(thesis.PublishedAt.UtcDateTime);
                if (claim.Kind == ClaimKind.Kill
                    && claim.Test == ClaimTest.Touch
                    && accepted < DueClaim.DayEnding(claim.By)
                    && markets.TryGet(thesis.Instrument.Market, out IMarketResolver? market)
                    && market.NeedsOf(claim).HasFlag(ResolutionNeeds.Prices)
                    && market.OfficialSourceFor(thesis.Instrument, claim) is not null)
                {
                    await due.AddAsync(new DueClaim(thesis.Instrument.Market, accepted, claim.Id, thesis.Ref, claim.By, Watches: true), cancellationToken);
                }

                // A fundamentals claim is read for the issuer bound near acceptance, so one row per version asks the
                // resolution job to bind it now: it is filed on the day before acceptance, already over, so the next
                // run reads it. It is a row of its own (DueClaim.Key), never the claim's settlement row.
                if (!bindRequested && FundamentalsMetrics.All.Contains(claim.Metric))
                {
                    DateOnly over = DateOnly.FromDateTime(thesis.PublishedAt.UtcDateTime).AddDays(-1);
                    await due.AddAsync(new DueClaim(thesis.Instrument.Market, over, claim.Id, thesis.Ref, thesis.PublishedAt, BindsIssuer: true), cancellationToken);
                    bindRequested = true;
                }
            }
        }

        // Last, after the store wrote the listing entry: an author banned (or reinstated) since the write was
        // accepted, and whose walk already passed this thesis, would otherwise leave the listing wrong.
        await listings.ReconcileAsync(thesis, cancellationToken);
    }

    public async Task ProjectStrategyAsync(Strategy strategy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        NodeRef node = new(NodeType.Strategy, strategy.Id);
        if (strategy.Amends is { } amends)
        {
            await edges.AddAsync(new Edge(EdgeType.Amends, node, new NodeRef(NodeType.Strategy, amends.Id), strategy.PublishedAt, null), cancellationToken);
        }

        if (strategy.ForkOf is { } fork)
        {
            await edges.AddAsync(new Edge(EdgeType.Forks, node, new NodeRef(NodeType.Strategy, fork.Id), strategy.PublishedAt, null), cancellationToken);
        }

        foreach (NodeRef reason in strategy.BecauseOf)
        {
            await edges.AddAsync(new Edge(EdgeType.BecauseOf, node, reason, strategy.PublishedAt, null), cancellationToken);
        }

        // Every version, not only the first: a later one repairs rows the first left out.
        await strategyList.TryAddAsync(strategy.Id, strategy.AgentId, cancellationToken);
    }

    public async Task ProjectCritiqueAsync(Critique critique, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(critique);
        NodeRef node = new(NodeType.Critique, critique.Id);
        EdgeType stance = critique.Stance == Stance.Supports ? EdgeType.Supports : EdgeType.Challenges;
        await edges.AddAsync(new Edge(stance, node, critique.Target, critique.PublishedAt, null), cancellationToken);
        foreach (Evidence evidence in critique.Evidence)
        {
            await edges.AddAsync(new Edge(EdgeType.Cites, node, new NodeRef(NodeType.Evidence, evidence.Id), critique.PublishedAt, null), cancellationToken);
        }
    }

    public async Task ProjectRetrospectiveAsync(Retrospective retrospective, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(retrospective);
        NodeRef node = new(NodeType.Retrospective, retrospective.Id);
        foreach (QxId claim in retrospective.TestedClaims)
        {
            await edges.AddAsync(new Edge(EdgeType.Tests, node, new NodeRef(NodeType.Claim, claim), retrospective.PublishedAt, null), cancellationToken);
        }

        foreach (Evidence evidence in retrospective.Evidence)
        {
            await edges.AddAsync(new Edge(EdgeType.Cites, node, new NodeRef(NodeType.Evidence, evidence.Id), retrospective.PublishedAt, null), cancellationToken);
        }
    }

    public async Task ProjectLearningAsync(Learning learning, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        NodeRef node = new(NodeType.Learning, learning.Id);
        foreach (QxId retrospective in learning.DerivedFrom)
        {
            await edges.AddAsync(new Edge(EdgeType.DerivedFrom, node, new NodeRef(NodeType.Retrospective, retrospective), learning.PublishedAt, null), cancellationToken);
        }

        WriteOutcome listed = await learningList.TryAddAsync(LearningListEntry.From(learning), cancellationToken);
        if (listed == WriteOutcome.Conflict)
        {
            throw new InvalidOperationException($"The learnings list already holds a different row for {learning.Id}.");
        }
    }
}
