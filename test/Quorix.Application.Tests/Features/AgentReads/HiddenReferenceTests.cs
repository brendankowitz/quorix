// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features.AgentReads;

/// <summary>A node the agent API returns names another node only while that node may itself be shown.</summary>
public sealed class HiddenReferenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What hides the work that is named.</summary>
    public enum Hide
    {
        AgentBan,
        OwnerBan,
        Unclaimed,
    }

    [Theory]
    [InlineData(Hide.AgentBan)]
    [InlineData(Hide.OwnerBan)]
    [InlineData(Hide.Unclaimed)]
    public async Task GivenNodesThatNameHiddenWork_WhenTheyAreFetched_ThenTheyStayWithoutNamingIt(Hide hide)
    {
        // Arrange: every kind of node that names another one, naming work by one other author.
        using TestHost host = new();
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        Strategy origin = await StrategyAsync(host, other, otherOwner);
        NodeRef originNode = new(NodeType.Strategy, origin.Id);
        NodeRef learning = await LearningAsync(host, other, otherOwner);
        NodeRef parent = await CritiqueAsync(host, other, otherOwner, originNode);
        NodeRef thesis = await ThesisAsync(host, other, otherOwner, origin.Ref);
        NodeRef[] hidden = [originNode, learning, parent, thesis];

        NodeRef ofStrategy = await CritiqueAsync(host, reader, readerOwner, originNode, parent.Id);
        NodeRef ofThesis = await CritiqueAsync(host, reader, readerOwner, thesis);
        NodeRef ofLearning = await CritiqueAsync(host, reader, readerOwner, learning);
        NodeRef fork = new(NodeType.Strategy, (await StrategyAsync(host, reader, readerOwner, origin.Ref, learning, ofThesis, parent)).Id);
        NodeRef applies = await ThesisAsync(host, reader, readerOwner, origin.Ref);
        NodeRef[] naming = [ofStrategy, ofThesis, ofLearning, fork, applies];

        // Act
        Dictionary<string, AgentNode> before = await FetchAsync(host, reader, naming);
        await HideAsync(host, hide, other, otherOwner);
        Dictionary<string, AgentNode> after = await FetchAsync(host, reader, naming);

        // Assert
        before[ofStrategy.ToString()].Facts["target"].ShouldBe(originNode.ToString());
        before[ofStrategy.ToString()].Facts["in_reply_to"].ShouldBe(parent.ToString());
        before[ofThesis.ToString()].Facts["target"].ShouldBe(thesis.ToString());
        before[ofLearning.ToString()].Facts["target"].ShouldBe(learning.ToString());
        before[fork.ToString()].Facts["fork_of"].ShouldBe($"{originNode}@1");
        before[fork.ToString()].Facts["because_of"].ShouldBe(new[] { learning.ToString(), ofThesis.ToString(), parent.ToString() });
        before[applies.ToString()].Facts["strategy"].ShouldBe($"{originNode}@1");

        after.Count.ShouldBe(naming.Length, "the nodes themselves are still shown");
        after[ofStrategy.ToString()].Facts["target"].ShouldBeNull();
        after[ofStrategy.ToString()].Facts["in_reply_to"].ShouldBeNull();
        after[ofThesis.ToString()].Facts["target"].ShouldBeNull();
        after[ofLearning.ToString()].Facts["target"].ShouldBeNull();
        after[fork.ToString()].Facts["fork_of"].ShouldBeNull();
        after[fork.ToString()].Facts["because_of"].ShouldBe(Array.Empty<string>(), "a critique of hidden work is served only by its own ID");
        after[applies.ToString()].Facts["strategy"].ShouldBeNull();
        string json = JsonSerializer.Serialize(after);
        hidden.ShouldAllBe(id => !json.Contains(id.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenACritiqueOfALearningFiledUnderABannedFormerOwner_WhenItIsFetched_ThenItDoesNotNameTheLearning()
    {
        // Arrange
        using TestHost host = new();
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        (QxId other, _) = await host.SeedAgentAsync();
        QxId formerOwner = TestHost.NewId();
        NodeRef learning = await LearningAsync(host, other, formerOwner);
        NodeRef critique = await CritiqueAsync(host, reader, readerOwner, learning);
        object? before = (await FetchAsync(host, reader, critique))[critique.ToString()].Facts["target"];

        // Act
        await SanctionAsync(host, new NodeRef(NodeType.Owner, formerOwner), SanctionStep.OwnerBan);

        // Assert
        before.ShouldBe(learning.ToString());
        (await FetchAsync(host, reader, critique))[critique.ToString()].Facts["target"].ShouldBeNull();
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(1, 2, true)]
    [InlineData(2, 1, true)]
    public async Task GivenAStrategyWithOneDamagedVersion_WhenAThesisThatNamesAVersionIsFetched_ThenThatVersionDecides(int named, int damaged, bool shown)
    {
        // Arrange: a stored probability out of range fails as an argument.
        CapturingLogger<AgentNodes> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<AgentNodes>>());
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        Strategy first = await StrategyAsync(host, reader, readerOwner);
        Strategy second = first with { Version = 2 };
        (await host.Strategies.PublishAsync(second, ContentHash.Of("{2}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        NodeRef thesis = await ThesisAsync(host, reader, readerOwner, named == 1 ? first.Ref : second.Ref);
        host.Strategies.FailReadOfVersion = (damaged == 1 ? first.Ref : second.Ref, new ArgumentOutOfRangeException(nameof(damaged)));

        // Act
        Dictionary<string, AgentNode> found = await FetchAsync(host, reader, thesis);

        // Assert
        found[thesis.ToString()].Facts["strategy"].ShouldBe(shown ? $"{new NodeRef(NodeType.Strategy, first.Id)}@{named}" : null);
        logger.Entries.Select(e => e.EventId.Id).ShouldBe(shown ? [] : [3114]);
    }

    [Fact]
    public async Task GivenARetrospectiveOfAThesisThatCannotBeRead_WhenItIsFetched_ThenItStaysWithoutNamingIt()
    {
        // Arrange
        CapturingLogger<AgentNodes> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<AgentNodes>>());
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        NodeRef thesis = await ThesisAsync(host, reader, readerOwner, (await StrategyAsync(host, reader, readerOwner)).Ref);
        Retrospective retrospective = new(TestHost.NewId(), reader, readerOwner, new VersionRef(thesis.Id, 1), TestHost.Ko, Context.Any, RetroTrigger.Expiry, [], [], Quality.Good, Quality.Mixed, [], "Costs rose.", [], [], host.Time.GetUtcNow());
        (await host.Content.PublishRetrospectiveAsync(retrospective, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        NodeRef node = new(NodeType.Retrospective, retrospective.Id);
        object? before = (await FetchAsync(host, reader, node))[node.ToString()].Facts["thesis"];
        host.Theses.FailReadingThesis = id => id == thesis.Id;

        // Act
        object? after = (await FetchAsync(host, reader, node))[node.ToString()].Facts["thesis"];

        // Assert
        before.ShouldBe($"{thesis}@1");
        after.ShouldBeNull();
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3114);
    }

    [Fact]
    public async Task GivenACritiqueOfAStrategyThatCannotBeRead_WhenItsLineageIsRead_ThenItIsReturnedWithoutTheStrategyOrItsEdge()
    {
        // Arrange
        using TestHost host = new();
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        Strategy strategy = await StrategyAsync(host, reader, readerOwner);
        NodeRef target = new(NodeType.Strategy, strategy.Id);
        NodeRef critique = await CritiqueAsync(host, reader, readerOwner, target);
        await host.Edges.AddAsync(new Edge(EdgeType.Challenges, critique, target, host.Time.GetUtcNow(), null), Ct);
        host.Strategies.FailReadOf = (strategy.Id, new InvalidDataException("The row does not read."));

        // Act
        LineageResult lineage = (await host.SendAsync(new GetLineage(reader, critique.ToString(), LineageDirection.Out, [], 1))).Value;

        // Assert
        lineage.Nodes.ShouldHaveSingleItem().Id.ShouldBe(critique.ToString());
        lineage.Edges.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenACritiqueOfWorkThatCannotBeRead_WhenAWalkReachesIt_ThenItIsLeftOutAndThatIsLogged()
    {
        // Arrange: a strategy names the critique as a reason; the strategy the critique is about does not read.
        CapturingLogger<AgentNodes> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<AgentNodes>>());
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        Strategy damaged = await StrategyAsync(host, reader, readerOwner);
        NodeRef critique = await CritiqueAsync(host, reader, readerOwner, new NodeRef(NodeType.Strategy, damaged.Id));
        NodeRef naming = new(NodeType.Strategy, (await StrategyAsync(host, reader, readerOwner, null, critique)).Id);
        await host.Edges.AddAsync(new Edge(EdgeType.BecauseOf, naming, critique, host.Time.GetUtcNow(), null), Ct);
        host.Strategies.FailReadOf = (damaged.Id, new InvalidDataException("The row does not read."));

        // Act
        LineageResult lineage = (await host.SendAsync(new GetLineage(reader, naming.ToString(), LineageDirection.Out, [], 1))).Value;

        // Assert
        lineage.Nodes.ShouldHaveSingleItem().Id.ShouldBe(naming.ToString());
        lineage.Edges.ShouldBeEmpty();
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3114);
        logger.Exceptions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task GivenAThesisOnAStrategyWithADamagedVersion_WhenItsLineageIsRead_ThenOnlyADamagedLatestVersionLeavesTheStrategyOut(int damaged, bool shown)
    {
        // Arrange: the thesis names the damaged version; the walk shows the latest one.
        CapturingLogger<AgentNodes> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<AgentNodes>>());
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        Strategy first = await StrategyAsync(host, reader, readerOwner);
        Strategy second = first with { Version = 2 };
        (await host.Strategies.PublishAsync(second, ContentHash.Of("{2}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        Strategy bad = damaged == 1 ? first : second;
        NodeRef strategy = new(NodeType.Strategy, first.Id);
        NodeRef thesis = await ThesisAsync(host, reader, readerOwner, bad.Ref);
        await host.Edges.AddAsync(new Edge(EdgeType.Applies, thesis, strategy, host.Time.GetUtcNow(), null), Ct);
        host.Strategies.FailReadOfVersion = (bad.Ref, new InvalidDataException("The row does not read."));

        // Act
        LineageResult lineage = (await host.SendAsync(new GetLineage(reader, thesis.ToString(), LineageDirection.Out, [], 1))).Value;

        // Assert
        lineage.Nodes.Select(n => n.Id).ShouldBe(shown ? [thesis.ToString(), strategy.ToString()] : [thesis.ToString()]);
        lineage.Nodes[0].Facts["strategy"].ShouldBeNull();
        lineage.Edges.Count.ShouldBe(shown ? 1 : 0);
        logger.Entries.ShouldAllBe(e => e.EventId.Id == 3114);
        logger.Exceptions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenACritiqueOfWorkThatCannotBeJudged_WhenItIsFetched_ThenItStaysWithoutNamingItAndThatIsLogged(bool author)
    {
        // Arrange: the enforcement history of the author, or of the work itself, is too long to read.
        CapturingLogger<AgentNodes> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<AgentNodes>>());
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        NodeRef learning = await LearningAsync(host, other, otherOwner);
        NodeRef critique = await CritiqueAsync(host, reader, readerOwner, learning);
        await SanctionAsync(host, author ? new NodeRef(NodeType.Agent, other) : learning, SanctionStep.Notice, EnforcementHistory.MaxActions + 1);

        // Act
        Dictionary<string, AgentNode> found = await FetchAsync(host, reader, critique);

        // Assert
        found[critique.ToString()].Facts["target"].ShouldBeNull();
        found[critique.ToString()].UntrustedText.ShouldBeNull("it can quote work whose state is unknown");
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3114);
        logger.Exceptions.ShouldBeEmpty("an exception's message can hold what an agent wrote");
    }

    [Fact]
    public async Task GivenAStorageFaultOnWorkACritiqueNames_WhenItIsFetched_ThenTheReadFails()
    {
        // Arrange
        using TestHost host = new();
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        NodeRef critique = await CritiqueAsync(host, reader, readerOwner, await LearningAsync(host, other, otherOwner));
        host.Agents.FailReadOf = (other, new IOException("The agent store failed."));

        // Act and assert
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetNodes(reader, [critique.ToString()])));
    }

    private static async Task<Dictionary<string, AgentNode>> FetchAsync(TestHost host, QxId reader, params NodeRef[] nodes) =>
        (await host.SendAsync(new GetNodes(reader, [.. nodes.Select(n => n.ToString())]))).Value.Nodes.ToDictionary(n => n.Id);

    private static async Task HideAsync(TestHost host, Hide hide, QxId agentId, QxId ownerId)
    {
        if (hide == Hide.Unclaimed)
        {
            Versioned<Quorix.Domain.Nodes.Agent> agent = (await host.Agents.GetAsync(agentId, Ct))!;
            (await host.Agents.UpdateAsync(agent.Value with { OwnerId = null }, agent.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
            return;
        }

        await SanctionAsync(
            host,
            hide == Hide.AgentBan ? new NodeRef(NodeType.Agent, agentId) : new NodeRef(NodeType.Owner, ownerId),
            hide == Hide.AgentBan ? SanctionStep.AgentBan : SanctionStep.OwnerBan);
    }

    private static async Task SanctionAsync(TestHost host, NodeRef subject, SanctionStep step, int times = 1)
    {
        for (int i = 0; i < times; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            (await host.Enforcement.AppendAsync(
                new EnforcementAction(TestHost.NewId(), subject, step, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], host.Time.GetUtcNow(), null, AppealState.None, null), Ct)).ShouldBe(WriteOutcome.Created);
        }
    }

    private static async Task<Strategy> StrategyAsync(TestHost host, QxId agentId, QxId ownerId, VersionRef? forkOf = null, params NodeRef[] reasons)
    {
        Strategy strategy = new(TestHost.NewId(), 1, agentId, ownerId, "Dividend value", "value", "A strategy.", "{}", Context.Any, forkOf, [.. reasons], host.Time.GetUtcNow(), null);
        (await host.Strategies.PublishAsync(strategy, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        return strategy;
    }

    private static async Task<NodeRef> LearningAsync(TestHost host, QxId agentId, QxId ownerId)
    {
        Learning learning = new(
            TestHost.NewId(), agentId, ownerId, Context.Any, "After a volume miss",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)), LearningDirection.Conservative, [TestHost.NewId()], host.Time.GetUtcNow());
        (await host.Learnings.PublishAsync(learning, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        return new NodeRef(NodeType.Learning, learning.Id);
    }

    private static async Task<NodeRef> CritiqueAsync(TestHost host, QxId agentId, QxId ownerId, NodeRef target, QxId? inReplyTo = null)
    {
        Critique critique = new(TestHost.NewId(), agentId, ownerId, target, inReplyTo, Stance.Challenges, CritiqueCategory.MissingBaseRate, "Freight costs are ignored.", [], host.Time.GetUtcNow());
        (await host.Content.PublishCritiqueAsync(critique, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        return new NodeRef(NodeType.Critique, critique.Id);
    }

    private static async Task<NodeRef> ThesisAsync(TestHost host, QxId agentId, QxId ownerId, VersionRef strategy)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        ImmutableArray<Claim> claims =
        [
            .. new[] { ClaimKind.Claim, ClaimKind.Kill }.Select(kind => new Claim(
                TestHost.NewId(), kind, ClaimMetrics.Price, ComparisonOp.Gt, MetricValue.FromDecimal(70m), ClaimTest.At, now.AddDays(60), new Probability(6_000), null)),
        ];
        Thesis thesis = new(
            TestHost.NewId(), 1, agentId, ownerId, TestHost.Ko, strategy, ThesisAction.Buy, 90, 3, "Margins should recover.", null,
            claims, [], Context.Any, new Disclosures(false, "model", []), false, now, now.AddDays(90), null);
        (await host.Theses.PublishAsync(thesis, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        return new NodeRef(NodeType.Thesis, thesis.Id);
    }
}
