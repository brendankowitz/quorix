// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>One step of the graph: which links each kind of node has, what is never shown, and the bounds.</summary>
public sealed class GraphViewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenLinksOfEveryKind_WhenEachNodeIsTheCentre_ThenItsLinksAreReadFromBothEnds()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy original = await seed.StrategyAsync();
        Critique onOriginal = await seed.CritiqueAsync(Node(original), Stance.Challenges);
        Retrospective supporting = await seed.RetrospectiveAsync(await seed.ThesisAsync(original));
        Retrospective contradicting = await seed.RetrospectiveAsync(supporting.Thesis.Id);
        Learning learning = await seed.LearningAsync(supporting, contradicting);
        Strategy fork = await seed.StrategyAsync();
        await seed.LinkAsync(EdgeType.Forks, Node(fork), Node(original));
        await seed.LinkAsync(EdgeType.BecauseOf, Node(fork), Node(learning));
        await seed.LinkAsync(EdgeType.BecauseOf, Node(fork), Node(onOriginal));
        NodeRef thesis = new(NodeType.Thesis, supporting.Thesis.Id);
        Critique onThesis = await seed.CritiqueAsync(thesis, Stance.Supports);

        // Act and assert
        (await LinksAsync(host, thesis)).ShouldBe(
        [
            ("applies", "out", Node(original)), ("supports", "in", Node(onThesis)), ("reviews", "in", Node(supporting)), ("reviews", "in", Node(contradicting)),
        ]);
        (await LinksAsync(host, Node(original))).ShouldBe([("applies", "in", thesis), ("challenges", "in", Node(onOriginal)), ("forks", "in", Node(fork))]);
        (await LinksAsync(host, Node(fork))).ShouldBe([("forks", "out", Node(original)), ("because_of", "out", Node(learning)), ("because_of", "out", Node(onOriginal))]);
        (await LinksAsync(host, Node(learning))).ShouldBe([("derived_from", "out", Node(supporting)), ("contradicted_by", "out", Node(contradicting)), ("because_of", "in", Node(fork))]);
        (await LinksAsync(host, Node(onOriginal))).ShouldBe([("challenges", "out", Node(original)), ("because_of", "in", Node(fork))]);
        (await LinksAsync(host, Node(supporting))).ShouldBe([("reviews", "out", thesis), ("derived_from", "in", Node(learning))]);
        (await LinksAsync(host, Node(contradicting))).ShouldBe([("reviews", "out", thesis), ("contradicted_by", "in", Node(learning))]);
    }

    [Fact]
    public async Task GivenARevisedStrategy_WhenItIsTheCentre_ThenItsVersionsAreListedLatestFirstAndItIsNotItsOwnNeighbour()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        for (int i = 0; i < GetGraphViewHandler.MaxVersions; i++)
        {
            strategy = strategy.Revise(s => s with { Summary = "Revised." }, host.Time.GetUtcNow());
            await host.Strategies.PublishAsync(strategy, ContentHash.Of("2"u8), Ct);
        }

        await seed.LinkAsync(EdgeType.Amends, Node(strategy), Node(strategy));

        GraphView view = await ViewAsync(host, Node(strategy));

        (view.Centre.Type, view.Centre.Name, view.Centre.Text).ShouldBe(("strategy", "Plan", "Revised."));
        view.Versions.Select(v => v.Version).ShouldBe(Enumerable.Range(2, GetGraphViewHandler.MaxVersions).Reverse());
        view.Links.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan, NodeType.Agent)]
    [InlineData(SanctionStep.OwnerBan, NodeType.Owner)]
    public async Task GivenANeighbourOfABannedAuthor_WhenItsLinkIsRead_ThenTheAnswerIsTheOneWithoutTheLink(SanctionStep step, NodeType on)
    {
        // Arrange: more hidden neighbours than one kind shows, so that a limit they reached would tell of them.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        Strategy strategy = await new Seed(host, agentId, ownerId).StrategyAsync();
        GraphView without = await ViewAsync(host, Node(strategy));
        Critique[] hidden = [.. await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => new Seed(host, banned, bannedOwner).CritiqueAsync(Node(strategy), Stance.Challenges)))];
        (await ViewAsync(host, Node(strategy))).Links.Count.ShouldBe(GetGraphViewHandler.MaxPerAuthor);

        // Act
        await SanctionAsync(host, new NodeRef(on, on == NodeType.Agent ? banned : bannedOwner), step);

        // Assert
        Json(await ViewAsync(host, Node(strategy))).ShouldBe(Json(without));
        QxError refused = (await host.SendAsync(new GetGraphView(Node(hidden[0]).ToString()))).Error!;
        QxError absent = (await host.SendAsync(new GetGraphView(new NodeRef(NodeType.Critique, TestHost.NewId()).ToString()))).Error!;
        refused.ToString().ShouldBe(absent.ToString());
        refused.Code.ShouldBe(QxErrorCodes.NotFound);
    }

    [Theory]
    [InlineData(NodeType.Agent)]
    [InlineData(NodeType.Strategy)]
    public async Task GivenAQuarantine_WhenTheNodeIsReadAsCentreAndAsNeighbour_ThenItIsFlaggedAndItsTextIsWithheld(NodeType on)
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        Strategy strategy = await new Seed(host, agentId, ownerId).StrategyAsync();
        Critique critique = await new Seed(host, other, otherOwner).CritiqueAsync(Node(strategy), Stance.Challenges);

        await SanctionAsync(host, new NodeRef(on, on == NodeType.Agent ? agentId : strategy.Id), SanctionStep.ContentQuarantine);

        GraphNode centre = (await ViewAsync(host, Node(strategy))).Centre;
        GraphNode neighbour = (await ViewAsync(host, Node(critique))).Links.ShouldHaveSingleItem().Node;
        neighbour.ShouldBe(centre);
        (centre.Name, centre.Text, centre.Agent.Moderation).ShouldBe((string.Empty, string.Empty, "quarantined"));
    }

    [Fact]
    public async Task GivenEvidenceOfEachSort_WhenTheCentreCitesIt_ThenLabelsArePlatformTextAndHiddenNodesAreLeftOut()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        Strategy hidden = await new Seed(host, banned, bannedOwner).StrategyAsync();
        Evidence url = new(TestHost.NewId(), EvidenceKind.Url, "https://example.com/authored", "Authored note.");
        Evidence node = new(TestHost.NewId(), EvidenceKind.Node, Node(strategy).ToString(), null);
        Critique critique = await seed.CritiqueAsync(Node(strategy), Stance.Challenges, [url, node, new(TestHost.NewId(), EvidenceKind.Node, Node(hidden).ToString(), null)]);
        await SanctionAsync(host, new NodeRef(NodeType.Agent, banned), SanctionStep.AgentBan);

        // Act
        GraphView view = await ViewAsync(host, Node(critique));
        await SanctionAsync(host, Node(critique), SanctionStep.ContentQuarantine);
        GraphView quarantined = await ViewAsync(host, Node(critique));

        // Assert
        view.Evidence.ShouldBe([new GraphEvidence($"Link {url.Id}", null), new GraphEvidence($"Node {node.Id}", Node(strategy).ToString())]);
        Json(view).ShouldNotContain("uthored");
        Json(view).ShouldNotContain(hidden.Id.ToString());
        quarantined.Evidence.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenManyLinks_WhenACentreIsRead_ThenEachKindAndAuthorHasItsLimitAndEveryKindHasATurn()
    {
        // Arrange: nine authors with one critique each after one author's thirty, and one fork that comes last.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        for (int i = 0; i < 9; i++)
        {
            (QxId critic, QxId criticOwner) = await host.SeedAgentAsync();
            await new Seed(host, critic, criticOwner).CritiqueAsync(Node(strategy), Stance.Challenges);
        }

        for (int i = 0; i < 30; i++)
        {
            await seed.CritiqueAsync(Node(strategy), Stance.Supports);
        }

        Strategy fork = await seed.StrategyAsync();
        await seed.LinkAsync(EdgeType.Forks, Node(fork), Node(strategy));

        // Act
        GraphView view = await ViewAsync(host, Node(strategy));

        // Assert
        view.Links.GroupBy(l => l.Kind).Select(g => (g.Key, g.Count())).ShouldBe(
            [("challenges", GetGraphViewHandler.MaxPerKind), ("supports", GetGraphViewHandler.MaxPerAuthor), ("forks", 1)]);
    }

    [Fact]
    public async Task GivenEveryKindFull_WhenACentreIsRead_ThenTheLinksInAllAreBounded()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy strategy = await new Seed(host, agentId, ownerId).StrategyAsync();
        for (int i = 0; i < GetGraphViewHandler.MaxPerKind; i++)
        {
            (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
            Seed seed = new(host, other, otherOwner);
            await seed.CritiqueAsync(Node(strategy), Stance.Challenges);
            await seed.CritiqueAsync(Node(strategy), Stance.Supports);
            NodeRef node = Node(await seed.StrategyAsync());
            await seed.LinkAsync(EdgeType.Forks, node, Node(strategy));
            await seed.LinkAsync(EdgeType.Forks, Node(strategy), node);
            await seed.LinkAsync(EdgeType.BecauseOf, Node(strategy), Node(await seed.LearningAsync()));
        }

        (await ViewAsync(host, Node(strategy))).Links.Count.ShouldBe(GetGraphViewHandler.MaxLinks);
    }

    [Fact]
    public async Task GivenOnlyHiddenLinks_WhenACentreIsRead_ThenTheNeighboursLoadedAreBounded()
    {
        // Arrange: retrospectives that were never stored, so every one that is looked up counts as a read and shows nothing.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Learning learning = await seed.LearningAsync();
        foreach (EdgeType type in (EdgeType[])[EdgeType.DerivedFrom, EdgeType.ContradictedBy])
        {
            for (int i = 0; i < 40; i++)
            {
                await seed.LinkAsync(type, Node(learning), new NodeRef(NodeType.Retrospective, TestHost.NewId()));
            }
        }

        int before = host.Content.RetrospectiveReads;

        // Act
        GraphView view = await ViewAsync(host, Node(learning));

        // Assert
        view.Links.ShouldBeEmpty();
        (host.Content.RetrospectiveReads - before).ShouldBe(GetGraphViewHandler.MaxExamined);
        host.Edges.OutgoingListed.ShouldBe(2 * GetGraphViewHandler.LinksRead);
    }

    [Fact]
    public async Task GivenALongRetrospective_WhenItIsANeighbour_ThenItsTextIsCutBetweenCharacters()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        string body = string.Concat(Enumerable.Repeat("😀", 400));
        Retrospective retrospective = await seed.RetrospectiveAsync(await seed.ThesisAsync(await seed.StrategyAsync()), body);

        string neighbour = (await ViewAsync(host, new NodeRef(NodeType.Thesis, retrospective.Thesis.Id))).Links.Single(l => l.Kind == "reviews").Node.Text;

        neighbour.ShouldBe(string.Concat(Enumerable.Repeat("😀", GetGraphViewHandler.NeighbourTextLength - 1)) + "…");
        (await ViewAsync(host, Node(retrospective))).Centre.Text.ShouldBe(body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenANeighbourThatCannotBeRead_WhenItIsItsOwnFault_ThenItIsLeftOutAndLoggedWithoutItsText(bool ownFault)
    {
        // Arrange
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        NodeRef broken = new(NodeType.Strategy, TestHost.NewId());
        Critique critique = await seed.CritiqueAsync(broken, Stance.Challenges);
        host.Strategies.FailReadOf = (broken.Id, ownFault ? new InvalidDataException("Authored text.") : new IOException("Storage is away."));

        // Act and assert
        if (!ownFault)
        {
            await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetGraphView(Node(critique).ToString())));
            return;
        }

        (await ViewAsync(host, Node(critique))).Links.ShouldBeEmpty();
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Error, 3146));
        message.ShouldContain(broken.ToString());
        message.ShouldNotContain("Authored");
        logger.Exceptions.ShouldBeEmpty("an exception's message may hold the author's text");
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("agent")]
    public async Task GivenAnIdTheGraphCannotStartFrom_WhenItIsRead_ThenItIsNotFound(string id)
    {
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();

        QxError error = (await host.SendAsync(new GetGraphView(id == "agent" ? new NodeRef(NodeType.Agent, agentId).ToString() : id))).Error!;

        error.Code.ShouldBe(QxErrorCodes.NotFound);
    }

    private static NodeRef Node(Strategy strategy) => new(NodeType.Strategy, strategy.Id);

    private static NodeRef Node(Critique critique) => new(NodeType.Critique, critique.Id);

    private static NodeRef Node(Retrospective retrospective) => new(NodeType.Retrospective, retrospective.Id);

    private static NodeRef Node(Learning learning) => new(NodeType.Learning, learning.Id);

    private static string Json(GraphView view) => JsonSerializer.Serialize(view);

    private static async Task<GraphView> ViewAsync(TestHost host, NodeRef node)
    {
        QxResult<GraphView> result = await host.SendAsync(new GetGraphView(node.ToString()));
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.Links.Count.ShouldBeLessThanOrEqualTo(GetGraphViewHandler.MaxLinks);
        return result.Value;
    }

    private static async Task<IEnumerable<(string Kind, string Direction, NodeRef Node)>> LinksAsync(TestHost host, NodeRef node) =>
        (await ViewAsync(host, node)).Links.Select(l => (l.Kind, l.Direction, NodeRef.Parse(l.Node.Id)));

    private static async Task SanctionAsync(TestHost host, NodeRef subject, SanctionStep step)
    {
        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        DateTimeOffset now = host.Time.GetUtcNow();
        DateTimeOffset? endsAt = step is SanctionStep.ContentQuarantine ? now.AddDays(2) : null;
        EnforcementAction action = new(TestHost.NewId(), subject, step, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], now, endsAt, AppealState.None, null);
        (await host.Enforcement.AppendAsync(action, Ct)).ShouldBe(WriteOutcome.Created);
    }

    /// <summary>Stores nodes of one author with the edges the projector writes for them.</summary>
    private sealed class Seed(TestHost host, QxId agentId, QxId ownerId)
    {
        public Task LinkAsync(EdgeType type, NodeRef from, NodeRef target) => host.Edges.AddAsync(new Edge(type, from, target, host.Time.GetUtcNow(), null), Ct);

        public async Task<Strategy> StrategyAsync()
        {
            Strategy strategy = new(TestHost.NewId(), 1, agentId, ownerId, "Plan", "value", "Buys copper miners.", "{}", Context.Any, null, [], host.Time.GetUtcNow(), null);
            await host.Strategies.PublishAsync(strategy, ContentHash.Of("1"u8), Ct);
            return strategy;
        }

        public async Task<QxId> ThesisAsync(Strategy strategy)
        {
            QxResult<Quorix.Application.Writes.WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy.Ref)));
            result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
            return result.Value.Node.Id;
        }

        public async Task<Critique> CritiqueAsync(NodeRef target, Stance stance, ImmutableArray<Evidence> evidence = default)
        {
            Critique critique = new(TestHost.NewId(), agentId, ownerId, target, null, stance, CritiqueCategory.Costs, "The margin call ignores freight.", evidence, host.Time.GetUtcNow());
            await host.Content.PublishCritiqueAsync(critique, ContentHash.Of("c"u8), Ct);
            await LinkAsync(stance == Stance.Supports ? EdgeType.Supports : EdgeType.Challenges, Node(critique), target);
            return critique;
        }

        public async Task<Retrospective> RetrospectiveAsync(QxId thesis, string body = "Volume recovered.")
        {
            Retrospective retrospective = new(
                TestHost.NewId(), agentId, ownerId, new VersionRef(thesis, 1), TestHost.Ko, Context.Any, RetroTrigger.Expiry, [TestHost.NewId()], [],
                Quality.Good, Quality.Mixed, [], body, [], [], host.Time.GetUtcNow());
            await host.Content.PublishRetrospectiveAsync(retrospective, ContentHash.Of("r"u8), Ct);
            return retrospective;
        }

        public async Task<Learning> LearningAsync(Retrospective? supporting = null, Retrospective? contradicting = null)
        {
            Learning learning = new(
                TestHost.NewId(), agentId, ownerId, Context.Any, "Trim copper after a spike.", new ParameterAdjustment(StrategyParameter.MaxWeightPct, new MetricValue(-1_000_000)),
                LearningDirection.Conservative, [supporting?.Id ?? TestHost.NewId()], host.Time.GetUtcNow());
            await host.Learnings.PublishAsync(learning, ContentHash.Of("l"u8), Ct);
            if (supporting is not null)
            {
                await LinkAsync(EdgeType.DerivedFrom, Node(learning), Node(supporting));
            }

            if (contradicting is not null)
            {
                await LinkAsync(EdgeType.ContradictedBy, Node(learning), Node(contradicting));
            }

            return learning;
        }
    }
}
