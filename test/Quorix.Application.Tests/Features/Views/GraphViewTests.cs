// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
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
            ("applies", "out", Node(original)), ("supports", "in", Node(onThesis)), .. InIdOrder(Node(supporting), Node(contradicting)).Select(r => ("reviews", "in", r)),
        ]);
        (await LinksAsync(host, Node(original))).ShouldBe([("applies", "in", thesis), ("challenges", "in", Node(onOriginal)), ("forks", "in", Node(fork))]);
        (await LinksAsync(host, Node(fork))).ShouldBe([("forks", "out", Node(original)), .. InIdOrder(Node(learning), Node(onOriginal)).Select(r => ("because_of", "out", r))]);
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
        view.Evidence.ShouldBe([new GraphEvidence("Link 1", null), new GraphEvidence("Node 2", Node(strategy).ToString())]);
        Json(view).ShouldNotContain("uthored");
        Json(view).ShouldNotContain(hidden.Id.ToString());
        quarantined.Evidence.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAThesisThatCitesNodesOfEverySort_WhenItsPageAndTheGraphAreRead_ThenBothListTheSameEvidenceAndNothingTellsOfTheRest()
    {
        // Arrange
        CapturingLogger<PublicEvidence> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<PublicEvidence>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy shown = await seed.StrategyAsync();
        Strategy quarantined = await seed.StrategyAsync();
        Strategy damaged = await seed.StrategyAsync();
        Strategy undecided = await seed.StrategyAsync();
        Strategy hidden = await new Seed(host, banned, bannedOwner).StrategyAsync();
        Learning filed = await new Seed(host, agentId, bannedOwner).LearningAsync();
        Evidence filing = new(TestHost.NewId(), EvidenceKind.Filing, "Authored reference", null);
        Evidence[] readable = [filing, Cite(Node(shown)), Cite(Node(quarantined)), Cite(new NodeRef(NodeType.Agent, agentId))];
        NodeRef[] unreadable = [Node(hidden), Node(filed), Node(damaged), Node(undecided), new(NodeType.Claim, TestHost.NewId())];
        QxId published = await seed.ThesisAsync(shown);
        Thesis thesis = (await host.Theses.GetAsync(published, 1, Ct))! with { Id = TestHost.NewId(), Evidence = [.. unreadable.Select(Cite), .. readable] };
        await host.Theses.PublishAsync(thesis, ContentHash.Of("t"u8), Ct);
        await SanctionAsync(host, new NodeRef(NodeType.Owner, bannedOwner), SanctionStep.OwnerBan);
        await SanctionAsync(host, Node(quarantined), SanctionStep.ContentQuarantine);
        host.Strategies.FailReadOf = (damaged.Id, new InvalidDataException("Authored text."));
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            await SanctionAsync(host, Node(undecided), SanctionStep.Notice);
        }

        // Act
        ThesisView page = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString()))).Value;
        GraphView graph = await ViewAsync(host, new NodeRef(NodeType.Thesis, thesis.Id));

        // Assert
        page.Evidence.Select(e => e.Label).ShouldBe(["Filing 1", "Node 2", "Node 3", "Node 4"], "a gap would tell that evidence was left out");
        graph.Evidence.Select(e => e.Label).ShouldBe(page.Evidence.Select(e => e.Label));
        graph.Evidence.Select(e => e.Node).ShouldBe([null, Node(shown).ToString(), Node(quarantined).ToString(), null], "the graph has no page for an agent");
        foreach (string answer in new[] { JsonSerializer.Serialize(page), Json(graph) })
        {
            unreadable.ShouldAllBe(n => !answer.Contains(n.Id.ToString()));
            thesis.Evidence.ShouldAllBe(e => !answer.Contains(e.Id.ToString()), "IDs made together are consecutive");
        }

        logger.Entries.Count.ShouldBe(4, "each page logs the damaged node and the one whose moderation history is too long to read");
        logger.Entries.ShouldAllBe(e => e.Level == LogLevel.Error && e.EventId.Id == 3140 && !e.Message.Contains("Authored"));
        foreach (Strategy unread in new[] { damaged, undecided })
        {
            logger.Entries.Count(e => e.Message.Contains(Node(unread).ToString())).ShouldBe(2);
        }

        logger.Exceptions.ShouldBeEmpty("an exception's message may hold the author's text");

        static Evidence Cite(NodeRef node) => new(TestHost.NewId(), EvidenceKind.Node, node.ToString(), null);
    }

    [Theory]
    [InlineData("author banned")]
    [InlineData("owner banned")]
    [InlineData("history too long")]
    [InlineData("missing")]
    public async Task GivenACritiqueOfWorkThatCannotBeShown_WhenItIsReached_ThenItIsNoNeighbourOrEvidenceAndAsTheCentreItTellsNothing(string why)
    {
        // Arrange: the critic, their strategy and their thesis stay visible.
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>());
        (QxId author, QxId owner) = await host.SeedAgentAsync();
        (QxId critic, QxId criticOwner) = await host.SeedAgentAsync();
        Seed seed = new(host, critic, criticOwner);
        NodeRef target = why == "missing" ? new NodeRef(NodeType.Strategy, TestHost.NewId()) : Node(await new Seed(host, author, owner).StrategyAsync());
        Critique critique = await seed.CritiqueAsync(target, Stance.Challenges, [new(TestHost.NewId(), EvidenceKind.Url, "https://example.com", null)]);
        Strategy strategy = await seed.StrategyAsync();
        await seed.LinkAsync(EdgeType.BecauseOf, Node(strategy), Node(critique));
        QxId published = await seed.ThesisAsync(strategy);
        Thesis citing = (await host.Theses.GetAsync(published, 1, Ct))! with { Id = TestHost.NewId(), Evidence = [new(TestHost.NewId(), EvidenceKind.Node, Node(critique).ToString(), null)] };
        await host.Theses.PublishAsync(citing, ContentHash.Of("t"u8), Ct);
        NodeRef thesis = new(NodeType.Thesis, citing.Id);
        switch (why)
        {
            case "author banned":
                await SanctionAsync(host, new NodeRef(NodeType.Agent, author), SanctionStep.AgentBan);
                break;
            case "owner banned":
                await SanctionAsync(host, new NodeRef(NodeType.Owner, owner), SanctionStep.OwnerBan);
                break;
            case "history too long":
                host.Enforcement.DamagedListOf = target;
                break;
        }

        // Act
        GraphView centre = await ViewAsync(host, Node(critique));
        GraphView neighbour = await ViewAsync(host, Node(strategy));
        GraphView evidence = await ViewAsync(host, thesis);
        ThesisView page = (await host.SendAsync(new GetThesisView(thesis.ToString()))).Value;

        // Assert
        (centre.Centre.Text, centre.Centre.Agent.Moderation, centre.Links.Count, centre.Evidence.Count).ShouldBe((string.Empty, "quarantined", 0, 0));
        Json(centre).ShouldNotContain(target.Id.ToString());
        neighbour.Links.Select(l => l.Kind).ShouldBe(["applies"], "the thesis, and not the critique behind the strategy");
        (evidence.Evidence.Count, page.Evidence.Count).ShouldBe((0, 0));
        foreach (string answer in new[] { Json(neighbour), Json(evidence), JsonSerializer.Serialize(page) })
        {
            answer.ShouldNotContain(critique.Id.ToString());
        }

        logger.Entries.Count.ShouldBe(why == "history too long" ? 2 : 0, "the critique as centre and as neighbour");
        logger.Exceptions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(SanctionStep.ContentQuarantine)]
    [InlineData(SanctionStep.ContentRemoval)]
    public async Task GivenACritiqueOfWithheldWork_WhenItIsCentreOrNeighbour_ThenItIsFlaggedWithoutItsText(SanctionStep step)
    {
        using TestHost host = new();
        (QxId author, QxId owner) = await host.SeedAgentAsync();
        (QxId critic, QxId criticOwner) = await host.SeedAgentAsync();
        Strategy target = await new Seed(host, author, owner).StrategyAsync();
        Seed seed = new(host, critic, criticOwner);
        Critique critique = await seed.CritiqueAsync(Node(target), Stance.Challenges, [new(TestHost.NewId(), EvidenceKind.Url, "https://example.com", null)]);
        Strategy strategy = await seed.StrategyAsync();
        await seed.LinkAsync(EdgeType.BecauseOf, Node(strategy), Node(critique));
        await SanctionAsync(host, Node(target), step);

        GraphView centre = await ViewAsync(host, Node(critique));
        GraphNode ofTarget = (await ViewAsync(host, Node(target))).Links.ShouldHaveSingleItem().Node;
        GraphNode ofStrategy = (await ViewAsync(host, Node(strategy))).Links.ShouldHaveSingleItem().Node;

        foreach (GraphNode node in new[] { centre.Centre, ofTarget, ofStrategy })
        {
            (node.Id, node.Text, node.Agent.Moderation).ShouldBe((Node(critique).ToString(), string.Empty, "quarantined"));
        }

        centre.Evidence.ShouldBeEmpty();
        centre.Links.Select(l => l.Node.Id).ShouldContain(Node(target).ToString());
    }

    [Theory]
    [InlineData("parent's author banned", "hidden")]
    [InlineData("parent missing", "hidden")]
    [InlineData("parent's history damaged", "hidden")]
    [InlineData("author further above banned", "hidden")]
    [InlineData("parent quarantined", "withheld")]
    [InlineData("nothing", "shown")]
    public async Task GivenAReply_WhenACritiqueAboveItIsNotShown_ThenTheReplyFollowsIt(string why, string expected)
    {
        // Arrange: the target, and the author of the reply, stay visible.
        CapturingLogger<GetGraphViewHandler> logger = new();
        CapturingLogger<PublicEvidence> evidenceLogger = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>();
            b.RegisterInstance(evidenceLogger).As<ILogger<PublicEvidence>>();
        });
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId first, QxId firstOwner) = await host.SeedAgentAsync();
        (QxId second, QxId secondOwner) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy target = await seed.StrategyAsync();
        Critique top = await new Seed(host, first, firstOwner).CritiqueAsync(Node(target), Stance.Challenges);
        Critique parent = await new Seed(host, second, secondOwner).CritiqueAsync(Node(target), Stance.Challenges, inReplyTo: top.Id);
        QxId answered = why == "parent missing" ? TestHost.NewId() : parent.Id;
        Critique reply = await seed.CritiqueAsync(Node(target), Stance.Supports, [new(TestHost.NewId(), EvidenceKind.Url, "https://example.com", null)], answered);
        Strategy changed = await seed.StrategyAsync();
        await seed.LinkAsync(EdgeType.BecauseOf, Node(changed), Node(reply));
        NodeRef citing = await seed.CitingAsync(changed, Node(reply));
        switch (why)
        {
            case "parent's author banned":
                await SanctionAsync(host, new NodeRef(NodeType.Agent, second), SanctionStep.AgentBan);
                break;
            case "author further above banned":
                await SanctionAsync(host, new NodeRef(NodeType.Agent, first), SanctionStep.AgentBan);
                break;
            case "parent's history damaged":
                host.Enforcement.DamagedListOf = Node(parent);
                break;
            case "parent quarantined":
                await SanctionAsync(host, Node(parent), SanctionStep.ContentQuarantine);
                break;
        }

        // Act
        GraphView centre = await ViewAsync(host, Node(reply));
        GraphView ofTarget = await ViewAsync(host, Node(target));
        GraphView ofStrategy = await ViewAsync(host, Node(changed));
        GraphView evidence = await ViewAsync(host, citing);
        ThesisView page = (await host.SendAsync(new GetThesisView(citing.ToString()))).Value;

        // Assert
        string text = expected == "shown" ? reply.Claim : string.Empty;
        string moderation = expected == "shown" ? "visible" : "quarantined";
        (centre.Centre.Text, centre.Centre.Agent.Moderation, centre.Evidence.Count).ShouldBe((text, moderation, expected == "shown" ? 1 : 0));
        centre.Links.Count.ShouldBe(expected == "hidden" ? 0 : 2);
        Json(centre).ShouldNotContain(answered.ToString());
        foreach (GraphView view in new[] { ofTarget, ofStrategy })
        {
            view.Links.Where(l => l.Node.Id == Node(reply).ToString()).Select(l => (l.Node.Text, l.Node.Agent.Moderation))
                .ShouldBe(expected == "hidden" ? [] : [(text, moderation)]);
        }

        (evidence.Evidence.Count, page.Evidence.Count).ShouldBe(expected == "hidden" ? (0, 0) : (1, 1));
        bool damaged = why is "parent missing" or "parent's history damaged";
        logger.Entries.Count(e => e.Message.Contains(Node(reply).ToString())).ShouldBe(damaged ? 3 : 0, "the reply as centre and as neighbour of both");
        evidenceLogger.Entries.Count(e => e.Message.Contains(Node(reply).ToString())).ShouldBe(damaged ? 2 : 0, "the graph and the page");
    }

    [Theory]
    [InlineData("absent", 0)]
    [InlineData("author banned", 0)]
    [InlineData("damaged", 1)]
    public async Task GivenACitedCritiqueThatCannotBeShown_WhenEvidenceIsRead_ThenItIsLeftOutAndOnlyDamageIsLogged(string why, int logged)
    {
        // Arrange: what the critique is about stays visible, and the strategy also has a link to the critique.
        CapturingLogger<GetGraphViewHandler> logger = new();
        CapturingLogger<PublicEvidence> evidenceLogger = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>();
            b.RegisterInstance(evidenceLogger).As<ILogger<PublicEvidence>>();
        });
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId critic, QxId criticOwner) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        NodeRef cited = why == "absent"
            ? new NodeRef(NodeType.Critique, TestHost.NewId())
            : Node(await new Seed(host, critic, criticOwner).CritiqueAsync(Node(strategy), Stance.Challenges));
        await seed.LinkAsync(EdgeType.BecauseOf, Node(strategy), cited);
        NodeRef citing = await seed.CitingAsync(strategy, cited);
        if (why == "author banned")
        {
            await SanctionAsync(host, new NodeRef(NodeType.Agent, critic), SanctionStep.AgentBan);
        }
        else if (why == "damaged")
        {
            host.Content.DamagedCritique = cited.Id;
        }

        // Act
        GraphView graph = await ViewAsync(host, citing);
        ThesisView page = (await host.SendAsync(new GetThesisView(citing.ToString()))).Value;
        IEnumerable<NodeRef> neighbours = (await LinksAsync(host, Node(strategy))).Select(l => l.Node);

        // Assert
        (graph.Evidence.Count, page.Evidence.Count).ShouldBe((0, 0));
        neighbours.ShouldNotContain(cited);
        evidenceLogger.Entries.Count.ShouldBe(logged * 2, "the graph and the page");
        (logger.Entries.Count > 0).ShouldBe(logged > 0);
    }

    [Fact]
    public async Task GivenALongThread_WhenItsTargetOrItsLastReplyIsTheCentre_ThenEachCritiqueIsReadOnce()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy target = await seed.StrategyAsync();
        List<Critique> thread = [];
        for (int i = 0; i < 6; i++)
        {
            thread.Add(await seed.CritiqueAsync(Node(target), Stance.Challenges, inReplyTo: thread.LastOrDefault()?.Id));
        }

        int before = host.Content.CritiqueReads;
        await ViewAsync(host, Node(target));
        int asTarget = host.Content.CritiqueReads - before;
        await ViewAsync(host, Node(thread[^1]));

        (asTarget, host.Content.CritiqueReads - before - asTarget).ShouldBe((thread.Count, thread.Count));
    }

    [Theory]
    [InlineData(SanctionStep.ContentQuarantine)]
    [InlineData(SanctionStep.ContentRemoval)]
    [InlineData(null)]
    public async Task GivenARetrospectiveOfWithheldWork_WhenItIsCentreOrNeighbour_ThenItIsFlaggedWithoutItsTextAndEvidenceMayStillPointToIt(SanctionStep? step)
    {
        // Arrange: without a step the thesis's moderation cannot be read.
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>();
            b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] });
        });
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        NodeRef thesis = new(NodeType.Thesis, await seed.ThesisAsync(strategy));
        Retrospective retrospective = await seed.RetrospectiveAsync(thesis.Id);
        Learning learning = await seed.LearningAsync(retrospective);
        NodeRef citing = await seed.CitingAsync(strategy, Node(retrospective));
        (await ViewAsync(host, Node(retrospective))).Centre.Text.ShouldBe(retrospective.Body);
        if (step is { } sanction)
        {
            await SanctionAsync(host, thesis, sanction);
        }
        else
        {
            host.Enforcement.DamagedListOf = thesis;
        }

        // Act
        GraphNode centre = (await ViewAsync(host, Node(retrospective))).Centre;
        GraphNode neighbour = (await ViewAsync(host, Node(learning))).Links.ShouldHaveSingleItem().Node;
        GraphView evidence = await ViewAsync(host, citing);

        // Assert
        foreach (GraphNode node in new[] { centre, neighbour })
        {
            (node.Id, node.Text, node.Agent.Moderation).ShouldBe((Node(retrospective).ToString(), string.Empty, "quarantined"));
        }

        evidence.Evidence.ShouldHaveSingleItem().Node.ShouldBe(Node(retrospective).ToString());
        logger.Entries.Count(e => e.EventId.Id == 3147 && e.Message.Contains(Node(retrospective).ToString())).ShouldBe(step is null ? 2 : 0);
        if (step is not null)
        {
            (await ViewAsync(host, thesis)).Links.Single(l => l.Kind == "reviews").Node.Text.ShouldBeEmpty();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAThesisOnAListingAnAgentProposed_WhenTheListingIsRemoved_ThenNothingInTheGraphTellsOfIt(bool removed)
    {
        // Arrange: a strategy linked to the thesis and to a critique of it, and a thesis that cites both the listing and the thesis.
        using TestHost host = new(b => b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] }));
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        ProposedInstrument listing = new(TestHost.NewId(), InstrumentRef.Create("ASX", "BHP"), AssetClass.Equity, "AUD", "Brokenhill", agentId, ownerId, host.Time.GetUtcNow());
        await host.Instruments.AddAsync(listing, Ct);
        Thesis plain = (await host.Theses.GetAsync(await seed.ThesisAsync(await seed.StrategyAsync()), 1, Ct))!;
        Thesis listed = plain with { Id = TestHost.NewId(), Instrument = listing.Ref };
        await host.Theses.PublishAsync(listed, ContentHash.Of("t"u8), Ct);
        NodeRef thesis = new(NodeType.Thesis, listed.Id);
        await seed.LinkAsync(EdgeType.Applies, thesis, Node(strategy));
        Retrospective retrospective = (await seed.RetrospectiveAsync(listed.Id)) with { Id = TestHost.NewId(), Instrument = listing.Ref };
        await host.Content.PublishRetrospectiveAsync(retrospective, ContentHash.Of("r2"u8), Ct);
        Critique critique = await seed.CritiqueAsync(thesis, Stance.Challenges);
        await seed.LinkAsync(EdgeType.BecauseOf, Node(strategy), Node(critique));
        Thesis citing = plain with { Id = TestHost.NewId(), Evidence = [Cite(listing.Node), Cite(thesis), Cite(Node(strategy))] };
        await host.Theses.PublishAsync(citing, ContentHash.Of("c"u8), Ct);
        if (removed)
        {
            await SanctionAsync(host, listing.Node, SanctionStep.ContentRemoval);
        }

        // Act
        IEnumerable<NodeRef> links = (await LinksAsync(host, Node(strategy))).Select(l => l.Node);
        List<bool> found = [];
        foreach (NodeRef node in new[] { thesis, Node(retrospective), listing.Node })
        {
            found.Add((await host.SendAsync(new GetGraphView(node.ToString()))).IsSuccess);
        }

        GraphView aboutIt = await ViewAsync(host, Node(critique));
        GraphView cites = await ViewAsync(host, new NodeRef(NodeType.Thesis, citing.Id));

        // Assert
        links.ShouldBe(removed ? [] : [Node(critique), thesis], ignoreOrder: true);
        found.ShouldBe([!removed, !removed, false], "the graph has no page for an instrument");
        aboutIt.Links.Count(l => l.Node.Id == thesis.ToString()).ShouldBe(removed ? 0 : 1);
        aboutIt.Centre.Text.Length.ShouldBe(removed ? 0 : critique.Claim.Length);
        cites.Evidence.Select(e => (e.Label, e.Node)).ShouldBe(removed
            ? [("Node 1", Node(strategy).ToString())]
            : [("Node 1", null), ("Node 2", thesis.ToString()), ("Node 3", Node(strategy).ToString())]);

        static Evidence Cite(NodeRef node) => new(TestHost.NewId(), EvidenceKind.Node, node.ToString(), null);
    }

    [Theory]
    [InlineData("KO", true)]
    [InlineData("AUTHORSWORDS", false)]
    public async Task GivenARemovedThesis_WhenItsSymbolIsNotInTheCatalog_ThenItItsRetrospectiveAndItsCritiqueAreNotShown(string symbol, bool shown)
    {
        // Arrange: such a symbol is the author's wording.
        using TestHost host = new(b => b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] }));
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        InstrumentRef instrument = InstrumentRef.Create(TestHost.Ko.Market, symbol);
        Thesis removed = (await host.Theses.GetAsync(await seed.ThesisAsync(await seed.StrategyAsync()), 1, Ct))! with { Id = TestHost.NewId(), Instrument = instrument };
        await host.Theses.PublishAsync(removed, ContentHash.Of("t"u8), Ct);
        NodeRef thesis = new(NodeType.Thesis, removed.Id);
        await seed.LinkAsync(EdgeType.Applies, thesis, Node(strategy));
        Retrospective retrospective = (await seed.RetrospectiveAsync(removed.Id)) with { Id = TestHost.NewId(), Instrument = instrument };
        await host.Content.PublishRetrospectiveAsync(retrospective, ContentHash.Of("r2"u8), Ct);
        Critique critique = await seed.CritiqueAsync(thesis, Stance.Challenges);
        await seed.LinkAsync(EdgeType.BecauseOf, Node(strategy), Node(critique));
        await SanctionAsync(host, thesis, SanctionStep.ContentRemoval);

        // Act
        IEnumerable<NodeRef> links = (await LinksAsync(host, Node(strategy))).Select(l => l.Node);
        bool thesisFound = (await host.SendAsync(new GetGraphView(thesis.ToString()))).IsSuccess;
        bool retrospectiveFound = (await host.SendAsync(new GetGraphView(Node(retrospective).ToString()))).IsSuccess;

        // Assert
        links.ShouldBe(shown ? [Node(critique), thesis] : [], ignoreOrder: true);
        (thesisFound, retrospectiveFound).ShouldBe((shown, shown));
    }

    [Fact]
    public async Task GivenAStorageFault_WhenAThesisPageReadsANodeItCites_ThenThePageFails()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy used = await seed.StrategyAsync();
        Strategy cited = await seed.StrategyAsync();
        QxId published = await seed.ThesisAsync(used);
        Thesis thesis = (await host.Theses.GetAsync(published, 1, Ct))! with { Id = TestHost.NewId(), Evidence = [new(TestHost.NewId(), EvidenceKind.Node, Node(cited).ToString(), null)] };
        await host.Theses.PublishAsync(thesis, ContentHash.Of("t"u8), Ct);
        host.Strategies.FailReadOf = (cited.Id, new IOException("Storage is away."));

        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, thesis.Id).ToString())));
    }

    [Fact]
    public async Task GivenManyLinks_WhenACentreIsRead_ThenEachKindAndAuthorHasItsLimit()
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
            await seed.ThesisAsync(strategy);
        }

        (await ViewAsync(host, Node(strategy))).Links.Count.ShouldBe(6 * GetGraphViewHandler.MaxPerKind);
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
        (host.Content.RetrospectiveReads - before).ShouldBe(2 * GetGraphViewHandler.LinksRead);
        host.Edges.OutgoingListed.ShouldBe(2 * GetGraphViewHandler.LinksRead);
    }

    [Theory]
    [InlineData(EdgeType.Forks, "out")]
    [InlineData(EdgeType.BecauseOf, "out")]
    [InlineData(EdgeType.Applies, "in")]
    [InlineData(EdgeType.Challenges, "in")]
    [InlineData(EdgeType.Supports, "in")]
    [InlineData(EdgeType.Forks, "in")]
    public async Task GivenManyHiddenLinksOfOneKind_WhenACentreIsRead_ThenTheOtherKindsShowWhatTheyDidWithoutThem(EdgeType type, string direction)
    {
        // Arrange: a full kind of each sort, the critiques all replies, so that they need the checks a thread needs.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed first = new(host, agentId, ownerId);
        Strategy strategy = await first.StrategyAsync();
        Critique top = await first.CritiqueAsync(Node(await first.StrategyAsync()), Stance.Challenges);
        Critique above = await first.CritiqueAsync(top.Target, Stance.Challenges, inReplyTo: top.Id);
        for (int i = 0; i < GetGraphViewHandler.MaxPerKind; i++)
        {
            (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
            Seed seed = new(host, other, otherOwner);
            await seed.CritiqueAsync(Node(strategy), Stance.Challenges, inReplyTo: above.Id);
            await seed.CritiqueAsync(Node(strategy), Stance.Supports, inReplyTo: above.Id);
            NodeRef node = Node(await seed.StrategyAsync());
            await seed.LinkAsync(EdgeType.Forks, node, Node(strategy));
            await seed.LinkAsync(EdgeType.Forks, Node(strategy), node);
            await seed.LinkAsync(EdgeType.BecauseOf, Node(strategy), Node(await seed.CritiqueAsync(node, Stance.Challenges, inReplyTo: above.Id)));
            await seed.ThesisAsync(strategy);
        }

        string kind = type switch { EdgeType.BecauseOf => "because_of", _ => type.ToString().ToLowerInvariant() };
        GraphLink[] before = [.. (await ViewAsync(host, Node(strategy))).Links.Where(l => (l.Kind, l.Direction) != (kind, direction))];
        before.Length.ShouldBe(5 * GetGraphViewHandler.MaxPerKind);

        // Act: links whose nodes are gone, and replies far down a thread whose first critique is by a banned author. The
        // IDs are the smallest there are, so they are read first.
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        Critique hidden = await new Seed(host, banned, bannedOwner).CritiqueAsync(top.Target, Stance.Challenges);
        for (int i = 1; i < CritiqueTargets.MaxParents; i++)
        {
            hidden = await first.CritiqueAsync(top.Target, Stance.Challenges, inReplyTo: hidden.Id);
        }

        await SanctionAsync(host, new NodeRef(NodeType.Agent, banned), SanctionStep.AgentBan);
        NodeType end = type switch { EdgeType.Applies => NodeType.Thesis, EdgeType.Forks => NodeType.Strategy, _ => NodeType.Critique };
        for (int i = 0; i < 40; i++)
        {
            NodeRef node = new(end, QxId.Create(1 + i, 0, 0));
            if (end == NodeType.Critique)
            {
                Critique reply = hidden with { Id = node.Id, Target = type == EdgeType.BecauseOf ? top.Target : Node(strategy), InReplyTo = hidden.Id };
                await host.Content.PublishCritiqueAsync(reply, ContentHash.Of("h"u8), Ct);
            }

            await first.LinkAsync(type, direction == "in" ? node : Node(strategy), direction == "in" ? Node(strategy) : node);
        }

        GraphView after = await ViewAsync(host, Node(strategy));

        // Assert: within its own kind, hidden links do use up the places.
        after.Links.Where(l => (l.Kind, l.Direction) != (kind, direction)).ShouldBe(before);
        after.Links.Where(l => (l.Kind, l.Direction) == (kind, direction)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenEvidenceDownLongThreads_WhenTheGraphAndTheThesisPageShowIt_ThenBothShowTheSame(bool preloaded)
    {
        // Arrange: the thesis page has read the critiques of its own thesis before it reads the evidence.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        NodeRef citing = new(NodeType.Thesis, TestHost.NewId());
        NodeRef about = preloaded ? citing : Node(strategy);
        NodeRef[] cited =
        [
            await ReplyUnderAsync(CritiqueTargets.MaxParents + 1),
            await ReplyUnderAsync(CritiqueTargets.MaxParents),
            await ReplyUnderAsync(CritiqueTargets.MaxParents),
            await ReplyUnderAsync(1),
            await ReplyUnderAsync(2),
        ];
        Thesis thesis = (await host.Theses.GetAsync(await seed.ThesisAsync(strategy), 1, Ct))! with
        {
            Id = citing.Id,
            Evidence = [.. cited.Select(c => new Evidence(TestHost.NewId(), EvidenceKind.Node, c.ToString(), null))],
        };
        await host.Theses.PublishAsync(thesis, ContentHash.Of("t"u8), Ct);

        // Act
        GraphView graph = await ViewAsync(host, citing);
        ThesisView page = (await host.SendAsync(new GetThesisView(citing.ToString()))).Value;

        // Assert: the first has more above it than is checked, and it and the second use up the list's 16.
        graph.Evidence.Select(e => e.Node).ShouldBe([cited[3].ToString()]);
        page.Evidence.Count.ShouldBe(graph.Evidence.Count);

        async Task<NodeRef> ReplyUnderAsync(int above)
        {
            Critique? last = null;
            for (int i = 0; i <= above; i++)
            {
                last = await seed.CritiqueAsync(about, Stance.Challenges, inReplyTo: last?.Id);
            }

            return Node(last!);
        }
    }

    [Theory]
    [InlineData(CritiqueTargets.MaxParents, 1)]
    [InlineData(CritiqueTargets.MaxParents + 1, 0)]
    public async Task GivenAReplyDownALongThread_WhenItIsTheCentre_ThenItHasLinksOnlyWhenAllAboveItIsChecked(int above, int links)
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy target = await seed.StrategyAsync();
        Critique reply = await seed.CritiqueAsync(Node(target), Stance.Challenges);
        for (int i = 0; i < above; i++)
        {
            reply = await seed.CritiqueAsync(Node(target), Stance.Challenges, inReplyTo: reply.Id);
        }

        GraphView view = await ViewAsync(host, Node(reply));

        view.Links.Count.ShouldBe(links);
        view.Centre.Text.ShouldBe(links == 0 ? string.Empty : reply.Claim);
    }

    [Fact]
    public async Task GivenThesesInEveryPlace_WhenTheGraphOrEvidenceReadsThem_ThenEachReadIsTheBoundedOne()
    {
        // Arrange: a thesis as centre, as neighbour, as the target of a critique, as what a retrospective reviews and as evidence.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        NodeRef thesis = new(NodeType.Thesis, await seed.ThesisAsync(strategy));
        Critique critique = await seed.CritiqueAsync(thesis, Stance.Challenges);
        Retrospective retrospective = await seed.RetrospectiveAsync(thesis.Id);
        Learning learning = await seed.LearningAsync(retrospective);
        await seed.LinkAsync(EdgeType.BecauseOf, Node(strategy), Node(critique));
        NodeRef citing = await seed.CitingAsync(strategy, thesis);

        // Act and assert
        foreach (NodeRef centre in new[] { thesis, Node(strategy), Node(critique), Node(retrospective), Node(learning), citing })
        {
            (int all, int bounded) = (host.Theses.HomeReads, host.Theses.BoundedReads);
            await ViewAsync(host, centre);
            (host.Theses.HomeReads - all).ShouldBeGreaterThan(0);
            (host.Theses.BoundedReads - bounded).ShouldBe(host.Theses.HomeReads - all, centre.ToString());
        }

        int before = host.Theses.BoundedReads;
        (await host.SendAsync(new GetThesisView(citing.ToString()))).Value.Evidence.Count.ShouldBe(1);
        (host.Theses.BoundedReads - before).ShouldBe(1, "the thesis it cites, not the page's own");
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
        Strategy fork = await seed.StrategyAsync();
        await seed.LinkAsync(EdgeType.Forks, Node(fork), broken);
        host.Strategies.FailReadOf = (broken.Id, ownFault ? new InvalidDataException("Authored text.") : new IOException("Storage is away."));

        // Act and assert
        if (!ownFault)
        {
            await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetGraphView(Node(fork).ToString())));
            return;
        }

        (await ViewAsync(host, Node(fork))).Links.ShouldBeEmpty();
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Error, 3146));
        message.ShouldContain(broken.ToString());
        message.ShouldNotContain("Authored");
        logger.Exceptions.ShouldBeEmpty("an exception's message may hold the author's text");
    }

    [Theory]
    [InlineData("links", true)]
    [InlineData("links", false)]
    [InlineData("reviews", true)]
    [InlineData("reviews", false)]
    [InlineData("version", true)]
    [InlineData("version", false)]
    public async Task GivenAPartOfTheCentreThatCannotBeRead_WhenItIsItsOwnFault_ThenOnlyThatPartIsLeftOutAndLogged(string part, bool ownFault)
    {
        // Arrange
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        await host.Strategies.PublishAsync(strategy.Revise(s => s with { Summary = "Revised." }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
        NodeRef thesis = new(NodeType.Thesis, await seed.ThesisAsync(strategy));
        await seed.RetrospectiveAsync(thesis.Id);
        NodeRef centre = part == "reviews" ? thesis : Node(strategy);
        await seed.CritiqueAsync(centre, Stance.Challenges);
        await seed.CritiqueAsync(centre, Stance.Supports);
        GraphView whole = await ViewAsync(host, centre);
        Exception failure = ownFault ? new InvalidDataException("Authored text.") : new IOException("Storage is away.");
        string named;
        switch (part)
        {
            case "links":
                host.Edges.FailListOf = (EdgeType.Challenges, failure);
                named = "challenges in";
                break;
            case "reviews":
                host.Content.FailListingRetrospectives = failure;
                named = "reviews in";
                break;
            default:
                host.Strategies.FailReadOfVersion = (new VersionRef(strategy.Id, 1), failure);
                named = "version 1";
                break;
        }

        // Act and assert
        if (!ownFault)
        {
            await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetGraphView(centre.ToString())));
            return;
        }

        GraphView view = await ViewAsync(host, centre);
        view.Links.ShouldBe(whole.Links.Where(l => $"{l.Kind} {l.Direction}" != named));
        view.Versions.ShouldBe(whole.Versions.Where(v => $"version {v.Version}" != named));
        (view.Links.Count + view.Versions.Count).ShouldBe(whole.Links.Count + whole.Versions.Count - 1);
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Error, 3147));
        message.ShouldContain(centre.ToString());
        message.ShouldContain(named);
        message.ShouldNotContain("Authored");
        logger.Exceptions.ShouldBeEmpty("an exception's message may hold the author's text");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("damaged")]
    [InlineData("fault")]
    public async Task GivenARetrospectiveWhoseThesisDoesNotRead_WhenItIsCentreOrNeighbour_ThenItsTextAndEvidenceAreWithheld(string why)
    {
        // Arrange
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        QxId thesis = why == "missing" ? TestHost.NewId() : await seed.ThesisAsync(await seed.StrategyAsync());
        Retrospective retrospective = (await seed.RetrospectiveAsync(thesis)) with
        {
            Id = TestHost.NewId(),
            Evidence = [new(TestHost.NewId(), EvidenceKind.Url, "https://example.com/authored", null)],
        };
        await host.Content.PublishRetrospectiveAsync(retrospective, ContentHash.Of("e"u8), Ct);
        Learning learning = await seed.LearningAsync(retrospective);
        if (why == "fault")
        {
            host.Theses.FailReadingWith = new IOException("Storage is away.");
            await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetGraphView(Node(retrospective).ToString())));
            await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetGraphView(Node(learning).ToString())));
            return;
        }

        host.Theses.FailReadingThesis = id => why == "damaged" && id == thesis;

        // Act
        GraphView centre = await ViewAsync(host, Node(retrospective));
        GraphNode neighbour = (await ViewAsync(host, Node(learning))).Links.ShouldHaveSingleItem().Node;

        // Assert
        (centre.Centre.Text, centre.Centre.Agent.Moderation, centre.Evidence.Count).ShouldBe((string.Empty, "quarantined", 0));
        neighbour.ShouldBe(centre.Centre);
        logger.Entries.Count(e => e.EventId.Id == 3147 && e.Message.Contains(Node(retrospective).ToString())).ShouldBe(2);
    }

    [Fact]
    public async Task GivenLinksNoWriteAllows_WhenACentreIsRead_ThenEachIsLeftOutAndLoggedAndTheRestIsServed()
    {
        // Arrange: a strategy cannot support one, and cannot be forked from a thesis; one row of each direction does not read at all.
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        Strategy original = await seed.StrategyAsync();
        NodeRef thesis = new(NodeType.Thesis, await seed.ThesisAsync(original));
        Critique good = await seed.CritiqueAsync(Node(strategy), Stance.Supports);
        Critique unread = await seed.CritiqueAsync(Node(strategy), Stance.Supports);
        host.Edges.DamagedFrom.Add(Node(unread));
        await seed.LinkAsync(EdgeType.Supports, Node(original), Node(strategy));
        await seed.LinkAsync(EdgeType.Forks, Node(strategy), Node(original));
        await seed.LinkAsync(EdgeType.Forks, Node(strategy), thesis);
        Strategy unreadTarget = await seed.StrategyAsync();
        await seed.LinkAsync(EdgeType.Forks, Node(strategy), Node(unreadTarget));
        host.Edges.DamagedTo.Add(Node(unreadTarget));

        // Act
        IEnumerable<(string, string, NodeRef)> links = await LinksAsync(host, Node(strategy));

        // Assert
        links.ShouldBe([("forks", "out", Node(original)), ("supports", "in", Node(good))]);
        logger.Entries.Select(e => e.EventId.Id).ShouldBe([3147, 3147, 3147, 3147]);
        logger.Entries.Count(e => e.Message.Contains("one link of supports in")).ShouldBe(2);
        logger.Entries.Count(e => e.Message.Contains("one link of forks out")).ShouldBe(2);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task GivenStorageThatAnswersInParts_WhenACentreIsRead_ThenEveryLinkIsFoundOrTheRequestFails(int perPage, bool found)
    {
        // Arrange: three links of a kind, one to a page; or pages with nothing on them that never end.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        NodeRef thesis = new(NodeType.Thesis, await seed.ThesisAsync(strategy));
        Strategy fork = await seed.StrategyAsync();
        for (int i = 0; i < GetGraphViewHandler.MaxPages; i++)
        {
            await seed.CritiqueAsync(thesis, Stance.Challenges);
            await seed.RetrospectiveAsync(thesis.Id);
            await seed.LinkAsync(EdgeType.Forks, Node(fork), Node(await seed.StrategyAsync()));
        }

        host.Edges.ShortPage = perPage;
        if (!found)
        {
            int before = host.Edges.PagesListed;
            await Should.ThrowAsync<TimeoutException>(() => host.SendAsync(new GetGraphView(thesis.ToString())));
            (host.Edges.PagesListed - before).ShouldBe(GetGraphViewHandler.MaxPages);
            return;
        }

        host.Content.ShortRetrospectivePage = perPage;

        // Act and assert
        (await LinksAsync(host, thesis)).GroupBy(l => l.Kind).Select(g => (g.Key, g.Count())).ShouldBe([("applies", 1), ("challenges", 3), ("reviews", 3)]);
        (await LinksAsync(host, Node(fork))).Count().ShouldBe(3);
    }

    [Fact]
    public async Task GivenAShortPage_WhenMoreLinksFollow_ThenOnlyTheRestOfTheFirstEightIsAskedFor()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        QxId thesis = await seed.ThesisAsync(strategy);
        for (int i = 0; i < 2 * GetGraphViewHandler.LinksRead; i++)
        {
            await seed.CritiqueAsync(new NodeRef(NodeType.Thesis, thesis), Stance.Challenges);
            await seed.RetrospectiveAsync(thesis);
            await seed.LinkAsync(EdgeType.Forks, Node(strategy), Node(await seed.StrategyAsync()));
        }

        host.Edges.ShortPage = host.Content.ShortRetrospectivePage = GetGraphViewHandler.LinksRead - 1;
        int before = host.Edges.RowsListed;

        await ViewAsync(host, new NodeRef(NodeType.Thesis, thesis));
        int ofThesis = host.Edges.RowsListed - before;
        before = host.Edges.OutgoingListed;
        await ViewAsync(host, Node(strategy));

        ofThesis.ShouldBe(GetGraphViewHandler.LinksRead + 1, "the critiques and the strategy it applies");
        host.Content.RetrospectiveIdsListed.ShouldBe(GetGraphViewHandler.LinksRead);
        (host.Edges.OutgoingListed - before).ShouldBe(GetGraphViewHandler.LinksRead);
    }

    [Theory]
    [InlineData(GetGraphViewHandler.LinksRead - 3, 1)]
    [InlineData(GetGraphViewHandler.LinksRead - 2, 0)]
    public async Task GivenDamagedEntriesInAThesissRetrospectives_WhenItIsTheCentre_ThenEachKeepsItsPlaceAndIsLogged(int missing, int shown)
    {
        // Arrange: entries for missing ones, one that does not read, one of another thesis, and then a sound one.
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        QxId thesis = await seed.ThesisAsync(strategy);
        Retrospective elsewhere = await seed.RetrospectiveAsync(await seed.ThesisAsync(strategy));
        Retrospective sound = await seed.RetrospectiveAsync(thesis);
        QxId?[] strays = [.. Enumerable.Range(0, missing).Select(_ => (QxId?)TestHost.NewId()), null, elsewhere.Id];
        host.Content.StrayRetrospectives.AddRange(strays.Select(id => (thesis, id)));

        // Act
        GraphView view = await ViewAsync(host, new NodeRef(NodeType.Thesis, thesis));

        // Assert
        view.Links.Where(l => l.Kind == "reviews").Select(l => l.Node.Id).ShouldBe(shown == 1 ? [Node(sound).ToString()] : []);
        logger.Entries.Count.ShouldBe(strays.Length);
        logger.Entries.ShouldContain(e => e.EventId.Id == 3147 && e.Message.Contains("one link of reviews in"));
        foreach (QxId id in strays.OfType<QxId>())
        {
            logger.Entries.ShouldContain(e => e.EventId.Id == 3146 && e.Message.Contains(id.ToString()));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAThesis_WhenItIsCentreOrNeighbour_ThenItSaysWhetherItIsSpeculativeAlsoWhileItsTextIsWithheld(bool speculative)
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy strategy = await seed.StrategyAsync();
        Thesis thesis = (await host.Theses.GetAsync(await seed.ThesisAsync(strategy), 1, Ct))! with { Id = TestHost.NewId(), Speculative = speculative };
        await host.Theses.PublishAsync(thesis, ContentHash.Of("t"u8), Ct);
        NodeRef node = new(NodeType.Thesis, thesis.Id);
        Critique critique = await seed.CritiqueAsync(node, Stance.Challenges);

        foreach (string moderation in new[] { "visible", "quarantined" })
        {
            GraphView centre = await ViewAsync(host, node);
            GraphView neighbour = await ViewAsync(host, Node(critique));
            foreach (GraphNode shown in new[] { centre.Centre, neighbour.Links.ShouldHaveSingleItem().Node })
            {
                (shown.Speculative, shown.Agent.Moderation).ShouldBe((speculative, moderation));
            }

            neighbour.Centre.Speculative.ShouldBeFalse();
            if (moderation == "visible")
            {
                await SanctionAsync(host, node, SanctionStep.ContentQuarantine);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAQuarantinedAuthor_WhenTheHistoryOfTheirWorkDoesNotRead_ThenItIsLeftOutAndAFaultFails(bool fault)
    {
        // Arrange
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        Strategy original = await new Seed(host, other, otherOwner).StrategyAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy fork = await seed.StrategyAsync();
        await seed.LinkAsync(EdgeType.Forks, Node(fork), Node(original));
        await SanctionAsync(host, new NodeRef(NodeType.Agent, other), SanctionStep.ContentQuarantine);
        (await ViewAsync(host, Node(fork))).Links.ShouldHaveSingleItem();

        // Act and assert
        if (fault)
        {
            host.Enforcement.FailListOf = Node(original);
            await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetGraphView(Node(fork).ToString())));
            return;
        }

        host.Enforcement.DamagedListOf = Node(original);
        (await ViewAsync(host, Node(fork))).Links.ShouldBeEmpty();
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3146);
    }

    [Theory]
    [InlineData("neighbour")]
    [InlineData("links")]
    [InlineData("version")]
    public async Task GivenAProgrammingError_WhenACentreIsRead_ThenTheRequestFails(string part)
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Seed seed = new(host, agentId, ownerId);
        Strategy original = await seed.StrategyAsync();
        Strategy fork = await seed.StrategyAsync();
        await host.Strategies.PublishAsync(fork.Revise(s => s with { Summary = "Revised." }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
        await seed.LinkAsync(EdgeType.Forks, Node(fork), Node(original));
        InvalidOperationException error = new("A bug.");
        switch (part)
        {
            case "neighbour":
                host.Strategies.FailReadOf = (original.Id, error);
                break;
            case "links":
                host.Edges.FailListOf = (EdgeType.Forks, error);
                break;
            default:
                host.Strategies.FailReadOfVersion = (new VersionRef(fork.Id, 1), error);
                break;
        }

        await Should.ThrowAsync<InvalidOperationException>(() => host.SendAsync(new GetGraphView(Node(fork).ToString())));
    }

    [Fact]
    public async Task GivenAnEarlierVersionThatIsGone_WhenTheCentreIsRead_ThenItIsLoggedAndTheRestIsListed()
    {
        CapturingLogger<GetGraphViewHandler> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<GetGraphViewHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy strategy = await new Seed(host, agentId, ownerId).StrategyAsync();
        Strategy later = strategy with { Id = TestHost.NewId(), Version = 3 };
        await host.Strategies.PublishAsync(later with { Version = 1 }, ContentHash.Of("1"u8), Ct);
        await host.Strategies.PublishAsync(later, ContentHash.Of("3"u8), Ct);

        GraphView view = await ViewAsync(host, Node(later));

        view.Versions.Select(v => v.Version).ShouldBe([3, 1]);
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Error, 3147));
        message.ShouldContain($"'version 2' of {Node(later)}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenALearningFiledUnderAFormerOwner_WhenThatOwnerIsBanned_ThenItIsNeitherCentreNorNeighbour(bool banned)
    {
        // Arrange: the learning's author now belongs to an owner in good standing.
        using TestHost host = new();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        (QxId agentId, QxId formerOwner) = await host.SeedAgentAsync();
        Retrospective retrospective = await new Seed(host, other, otherOwner).RetrospectiveAsync(TestHost.NewId());
        Learning learning = await new Seed(host, agentId, formerOwner).LearningAsync(retrospective);
        QxId laterOwner = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(laterOwner, "Later owner", IdentityVerified: false, host.Time.GetUtcNow()), Ct);
        Versioned<Agent> agent = (await host.Agents.GetAsync(agentId, Ct))!;
        (await host.Agents.UpdateAsync(agent.Value.WithOwner(laterOwner, host.Time.GetUtcNow()), agent.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);

        // Act
        if (banned)
        {
            await SanctionAsync(host, new NodeRef(NodeType.Owner, formerOwner), SanctionStep.OwnerBan);
        }

        // Assert
        (await host.SendAsync(new GetGraphView(Node(learning).ToString()))).IsSuccess.ShouldBe(!banned);
        (await ViewAsync(host, Node(retrospective))).Links.Any(l => l.Node.Id == Node(learning).ToString()).ShouldBe(!banned);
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

    // The stores order the links of one kind by the other end's reference, whichever was recorded first.
    private static IEnumerable<NodeRef> InIdOrder(params NodeRef[] nodes) => nodes.OrderBy(n => n.ToString(), StringComparer.Ordinal);

    private static string Json(GraphView view) => JsonSerializer.Serialize(view);

    private static async Task<GraphView> ViewAsync(TestHost host, NodeRef node)
    {
        QxResult<GraphView> result = await host.SendAsync(new GetGraphView(node.ToString()));
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.Links.Count.ShouldBeLessThanOrEqualTo(6 * GetGraphViewHandler.MaxPerKind);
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

        public async Task<Critique> CritiqueAsync(NodeRef target, Stance stance, ImmutableArray<Evidence> evidence = default, QxId? inReplyTo = null)
        {
            Critique critique = new(TestHost.NewId(), agentId, ownerId, target, inReplyTo, stance, CritiqueCategory.Costs, "The margin call ignores freight.", evidence, host.Time.GetUtcNow());
            await host.Content.PublishCritiqueAsync(critique, ContentHash.Of("c"u8), Ct);
            await LinkAsync(stance == Stance.Supports ? EdgeType.Supports : EdgeType.Challenges, Node(critique), target);
            return critique;
        }

        /// <summary>A thesis whose only evidence points to <paramref name="cited"/>.</summary>
        public async Task<NodeRef> CitingAsync(Strategy strategy, NodeRef cited)
        {
            Thesis thesis = (await host.Theses.GetAsync(await ThesisAsync(strategy), 1, Ct))! with
            {
                Id = TestHost.NewId(),
                Evidence = [new(TestHost.NewId(), EvidenceKind.Node, cited.ToString(), null)],
            };
            await host.Theses.PublishAsync(thesis, ContentHash.Of("t"u8), Ct);
            return new NodeRef(NodeType.Thesis, thesis.Id);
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
