// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>Stored nodes for the strategy views, written straight to the stores so tests can also store what no write allows.</summary>
internal static class StrategySeeds
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Stores version 1 of a strategy with its listing rows and, for a fork, its edge.</summary>
    public static async Task<Strategy> StrategyAsync(TestHost host, QxId agentId, string name = "Dividend value", VersionRef? forkOf = null, Context? context = null, params NodeRef[] reasons)
    {
        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        Strategy strategy = new(
            TestHost.NewId(), 1, agentId, TestHost.NewId(), name, "value", $"Summary of {name}.", "{\"lookback\":5}",
            context ?? Context.Any, forkOf, [.. reasons], host.Time.GetUtcNow(), null);
        await PublishAsync(host, strategy);
        await host.StrategyList.TryAddAsync(strategy.Id, agentId, Ct);
        if (forkOf is { } origin)
        {
            await host.Edges.AddAsync(new Edge(EdgeType.Forks, Node(strategy), new NodeRef(NodeType.Strategy, origin.Id), host.Time.GetUtcNow(), null), Ct);
        }

        return strategy;
    }

    public static async Task<Strategy> AmendAsync(TestHost host, Strategy earlier, string? name = null, params NodeRef[] reasons)
    {
        Strategy next = earlier with
        {
            Version = earlier.Version + 1,
            Name = name ?? earlier.Name,
            Summary = $"Summary of version {earlier.Version + 1}.",
            ForkOf = null,
            BecauseOf = [.. reasons],
            PublishedAt = earlier.PublishedAt.AddDays(1),
        };
        await PublishAsync(host, next);
        return next;
    }

    public static async Task<NodeRef> LearningAsync(TestHost host, QxId agentId, string condition = "After a volume miss", QxId? ownerId = null)
    {
        Learning learning = new(
            TestHost.NewId(), agentId, ownerId ?? await OwnerOfAsync(host, agentId), Context.Any, condition,
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)), LearningDirection.Conservative, [TestHost.NewId()], host.Time.GetUtcNow());
        (await host.Learnings.PublishAsync(learning, Hash(learning.Id.ToString()), Ct)).ShouldBe(WriteOutcome.Created);
        return new NodeRef(NodeType.Learning, learning.Id);
    }

    public static async Task<NodeRef> CritiqueAsync(TestHost host, QxId agentId, NodeRef target, string claim = "Freight costs are ignored.", QxId? inReplyTo = null)
    {
        Critique critique = new(
            TestHost.NewId(), agentId, await OwnerOfAsync(host, agentId), target, inReplyTo, Stance.Challenges, CritiqueCategory.MissingBaseRate, claim, [], host.Time.GetUtcNow());
        (await host.Content.PublishCritiqueAsync(critique, Hash(critique.Id.ToString()), Ct)).ShouldBe(WriteOutcome.Created);
        NodeRef node = new(NodeType.Critique, critique.Id);
        await host.Edges.AddAsync(new Edge(EdgeType.Challenges, node, target, critique.PublishedAt, null), Ct);
        return node;
    }

    /// <summary>Stores version 1 of a thesis with <paramref name="claims"/> claims and a kill criterion, and the edge to its strategy.</summary>
    public static async Task<Thesis> ThesisAsync(TestHost host, QxId agentId, VersionRef strategy, ThesisAction action = ThesisAction.Buy, int claims = 1, InstrumentRef? instrument = null)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        Thesis thesis = new(
            TestHost.NewId(), 1, agentId, await OwnerOfAsync(host, agentId), instrument ?? TestHost.Ko, strategy, action, 90, 3, "Margins should recover.", null,
            Claims(claims, now), [], Context.Any, new Disclosures(false, "model", []), false, now, now.AddDays(90), null);
        await PublishAsync(host, thesis);
        return thesis;
    }

    public static async Task<Thesis> ReviseAsync(TestHost host, Thesis earlier, VersionRef? strategy = null, ThesisAction? action = null, int claims = 1)
    {
        Thesis next = earlier with
        {
            Version = earlier.Version + 1,
            Strategy = strategy ?? earlier.Strategy,
            Action = action ?? earlier.Action,
            Claims = Claims(claims, earlier.PublishedAt),
        };
        await PublishAsync(host, next);
        return next;
    }

    public static async Task DecideAsync(TestHost host, Thesis thesis, int claim, Verdict verdict) =>
        (await host.Theses.TryRecordResolutionAsync(
            new ClaimResolution(thesis.Claims[claim].Id, thesis.Ref, verdict, host.Time.GetUtcNow(), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct)).ShouldBeTrue();

    public static async Task SanctionAsync(TestHost host, NodeRef subject, SanctionStep step, int times = 1)
    {
        for (int i = 0; i < times; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            DateTimeOffset now = host.Time.GetUtcNow();
            DateTimeOffset? endsAt = step is SanctionStep.ContentQuarantine ? now.AddDays(2) : null;
            (await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), subject, step, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], now, endsAt, AppealState.None, null), Ct)).ShouldBe(WriteOutcome.Created);
        }
    }

    public static NodeRef Node(Strategy strategy) => new(NodeType.Strategy, strategy.Id);

    public static NodeRef Node(Thesis thesis) => new(NodeType.Thesis, thesis.Id);

    public static NodeRef Agent(QxId agentId) => new(NodeType.Agent, agentId);

    private static async Task PublishAsync(TestHost host, Strategy strategy) =>
        (await host.Strategies.PublishAsync(strategy, Hash(strategy.Ref.ToString()), Ct)).ShouldBe(WriteOutcome.Created);

    private static async Task PublishAsync(TestHost host, Thesis thesis)
    {
        (await host.Theses.PublishAsync(thesis, Hash(thesis.Ref.ToString()), Ct)).ShouldBe(WriteOutcome.Created);
        await host.Edges.AddAsync(new Edge(EdgeType.Applies, Node(thesis), new NodeRef(NodeType.Strategy, thesis.Strategy.Id), host.Time.GetUtcNow(), null), Ct);
    }

    private static ImmutableArray<Claim> Claims(int count, DateTimeOffset now) =>
    [
        .. Enumerable.Range(0, count + 1).Select(i => new Claim(
            TestHost.NewId(), i == count ? ClaimKind.Kill : ClaimKind.Claim, ClaimMetrics.Price, ComparisonOp.Gt,
            MetricValue.FromDecimal(70m), ClaimTest.At, now.AddDays(60), new Probability(6_000), null)),
    ];

    private static async Task<QxId> OwnerOfAsync(TestHost host, QxId agentId) => (await host.Agents.GetAsync(agentId, Ct))!.Value.OwnerId!.Value;

    private static ContentHash Hash(string seed) => ContentHash.Of(Encoding.UTF8.GetBytes(seed));
}
