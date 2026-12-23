// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.ProposeLearning;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Tests.Features.Views;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// A reply can quote the critiques above it, and a retrospective its thesis, so neither shows more than those do.
/// </summary>
public sealed class QuotedWorkTests
{
    private const string Quote = "It says SECRET.";

    /// <summary>The reads that serve replies.</summary>
    public enum Read
    {
        ThesisPage,
        Get,
        Lineage,
        Debate,
        Digest,
    }

    public static TheoryData<Read, SanctionStep, bool> WithheldParents()
    {
        TheoryData<Read, SanctionStep, bool> cases = [];
        foreach (Read read in Enum.GetValues<Read>())
        {
            cases.Add(read, SanctionStep.ContentQuarantine, false);
            cases.Add(read, SanctionStep.ContentRemoval, false);
            cases.Add(read, SanctionStep.ContentQuarantine, true);
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(WithheldParents))]
    public async Task GivenAReplyThatQuotesACritique_WhenThatCritiqueIsWithheld_ThenNoReadServesTheReplysText(Read read, SanctionStep step, bool onTheAuthor)
    {
        // Arrange: the thesis and the replier are not sanctioned.
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        string before = await ReadAsync(host, read, thread);

        // Act
        await StrategySeeds.SanctionAsync(host, onTheAuthor ? StrategySeeds.Agent(thread.Critic) : thread.Parent, step);
        string after = await ReadAsync(host, read, thread);

        // Assert
        before.ShouldContain("SECRET");
        after.ShouldNotContain("SECRET");
        if (read != Read.ThesisPage)
        {
            after.ShouldContain(thread.Reply.ToString(), Case.Sensitive, "the reply itself is still listed");
        }
    }

    [Theory]
    [InlineData(Read.ThesisPage)]
    [InlineData(Read.Lineage)]
    [InlineData(Read.Debate)]
    [InlineData(Read.Digest)]
    public async Task GivenAReplyToACritique_WhenThatCritiquesAuthorIsBanned_ThenTheReplyIsNotListed(Read read)
    {
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);

        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(thread.Critic), SanctionStep.AgentBan);
        string after = await ReadAsync(host, read, thread);

        after.ShouldNotContain("SECRET");
        after.ShouldNotContain(thread.Reply.ToString());
        after.ShouldNotContain(thread.Parent.ToString());
    }

    [Fact]
    public async Task GivenAReplyToAHiddenCritique_WhenItIsFetchedByItsId_ThenItNamesTheTargetButNotTheCritiqueAndHasNoText()
    {
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        AgentNode before = await FetchAsync(host, thread.Author, thread.Reply);

        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(thread.Critic), SanctionStep.AgentBan);
        AgentNode after = await FetchAsync(host, thread.Author, thread.Reply);

        before.Facts["in_reply_to"].ShouldBe(thread.Parent.ToString());
        (after.Quarantined, after.UntrustedText, after.Facts["in_reply_to"], after.Facts["target"]).ShouldBe((true, null, null, thread.Thesis.ToString()));
    }

    [Theory]
    [InlineData(CritiqueTargets.MaxParents, 0, true)]
    [InlineData(CritiqueTargets.MaxParents + 1, 0, false)]
    [InlineData(3, 1, false)]
    public async Task GivenALongThread_WhenItsLastReplyIsFetched_ThenItsTextNeedsEveryCritiqueAboveItToBeShown(int above, int quarantined, bool shown)
    {
        // Arrange: each critique answers the one before it.
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        List<NodeRef> chain = await ChainAsync(host, thread, null, above);

        if (quarantined > 0)
        {
            await StrategySeeds.SanctionAsync(host, chain[0], SanctionStep.ContentQuarantine);
        }

        // Act
        AgentNode last = await FetchAsync(host, thread.Author, chain[^1]);

        // Assert
        (last.UntrustedText is not null).ShouldBe(shown);
        last.Quarantined.ShouldBe(!shown);
    }

    [Fact]
    public async Task GivenManyLongThreads_WhenOneRequestFetchesThem_ThenTheParentsReadAreBoundedAndTheRestHaveNoText()
    {
        // Arrange: ten replies, each under its own full-length chain.
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        List<string> last = [];
        for (int t = 0; t < 10; t++)
        {
            last.Add((await ChainAsync(host, thread, null, CritiqueTargets.MaxParents))[^1].ToString());
        }

        // Act
        IReadOnlyList<AgentNode> found = (await host.SendAsync(new GetNodes(thread.Author, last))).Value.Nodes;

        // Assert
        found.Count.ShouldBe(10);
        found.Count(n => n.UntrustedText is not null).ShouldBe(CritiqueTargets.MaxParentReads / (CritiqueTargets.MaxParents - 1), "the critique a reply answers is not counted");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenARequestThatHasReadItsLimitOfParents_WhenItReachesAReplyToAHiddenCritique_ThenItStillFollowsThatCritique(bool walk)
    {
        // Arrange: six replies under full-length chains, then one to a critique whose author is banned, and one to a shown one.
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        List<NodeRef> replies = [];
        for (int t = 0; t <= CritiqueTargets.MaxParentReads / CritiqueTargets.MaxParents; t++)
        {
            replies.Add((await ChainAsync(host, thread, null, CritiqueTargets.MaxParents))[^1]);
        }

        NodeRef open = (await ChainAsync(host, thread, null, 1))[^1];
        NodeRef banned = await StrategySeeds.CritiqueAsync(host, thread.Critic, thread.Thesis);
        NodeRef reply = await StrategySeeds.CritiqueAsync(host, thread.Replier, thread.Thesis, Quote, banned.Id);
        replies.AddRange([open, reply]);
        NodeRef strategy = StrategySeeds.Node(await StrategySeeds.StrategyAsync(host, thread.Author, "Naming", null, null, [.. replies]));
        foreach (NodeRef reason in replies)
        {
            await host.Edges.AddAsync(new Edge(EdgeType.BecauseOf, strategy, reason, host.Time.GetUtcNow(), null), TestContext.Current.CancellationToken);
        }

        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(thread.Critic), SanctionStep.AgentBan);

        // Act
        IReadOnlyList<AgentNode> found = walk
            ? (await host.SendAsync(new GetLineage(thread.Author, strategy.ToString(), LineageDirection.Out, [], 1))).Value.Nodes
            : (await host.SendAsync(new GetNodes(thread.Author, [.. replies.Select(r => r.ToString())]))).Value.Nodes;

        // Assert
        JsonSerializer.Serialize(found).ShouldNotContain(banned.ToString());
        AgentNode? hidden = found.SingleOrDefault(n => n.Id == reply.ToString());
        (hidden is null).ShouldBe(walk, "only its own ID reaches it");
        hidden?.UntrustedText.ShouldBeNull();
        found.Single(n => n.Id == open.ToString()).UntrustedText.ShouldNotBeNull("the critique it answers is always read");
    }

    [Fact]
    public async Task GivenAHiddenCritiqueJustPastTheLimit_WhenAWalkReachesTheReply_ThenItIsListedWithoutTextAndDoesNotNameTheHiddenReplyAboveIt()
    {
        // Arrange: the banned critique is one further above the last reply than is checked.
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        List<NodeRef> chain = await ChainAsync(host, thread, thread.Parent, CritiqueTargets.MaxParents);
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(thread.Critic), SanctionStep.AgentBan);

        // Act
        IReadOnlyList<AgentNode> found = (await host.SendAsync(new GetLineage(thread.Author, thread.Thesis.ToString(), LineageDirection.In, [], 1))).Value.Nodes;

        // Assert
        string above = chain[^2].ToString();
        found.ShouldNotContain(n => n.Id == above);
        AgentNode last = found.Single(n => n.Id == chain[^1].ToString());
        (last.Quarantined, last.UntrustedText, last.Facts["in_reply_to"]).ShouldBe((true, null, null));
    }

    [Fact]
    public async Task GivenAWalkFromAReplyToAHiddenCritique_WhenItIsRead_ThenNoEdgeIsFollowed()
    {
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        LineageResult before = await WalkAsync();

        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(thread.Critic), SanctionStep.AgentBan);
        LineageResult after = await WalkAsync();

        before.Edges.ShouldNotBeEmpty();
        after.Nodes.ShouldHaveSingleItem().Id.ShouldBe(thread.Reply.ToString());
        after.Edges.ShouldBeEmpty();

        async Task<LineageResult> WalkAsync() => (await host.SendAsync(new GetLineage(thread.Author, thread.Reply.ToString(), LineageDirection.Both, [], 1))).Value;
    }

    [Fact]
    public async Task GivenACritiqueByAQuarantinedAuthorWhoseOwnHistoryIsTooLong_WhenAReplyToItIsReached_ThenItIsLeftOutAndLogged()
    {
        // Arrange: the author's quarantine alone would only withhold the text.
        CapturingLogger<AgentNodes> logger = new();
        using TestHost host = Host(logger);
        Thread thread = await ThreadAsync(host);
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(thread.Critic), SanctionStep.ContentQuarantine);
        await StrategySeeds.SanctionAsync(host, thread.Parent, SanctionStep.Notice, EnforcementHistory.MaxActions + 1);

        // Act
        string walk = await ReadAsync(host, Read.Lineage, thread);

        // Assert
        walk.ShouldNotContain(thread.Reply.ToString());
        logger.Entries.ShouldNotBeEmpty();
        logger.Entries.ShouldAllBe(e => e.EventId.Id == 3114);
    }

    [Fact]
    public async Task GivenAReplyToAHiddenCritiqueAsAReason_WhenTheStrategyIsFetched_ThenItIsNotNamed()
    {
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        NodeRef strategy = StrategySeeds.Node(await StrategySeeds.StrategyAsync(host, thread.Author, "Naming", null, null, thread.Reply));
        string before = JsonSerializer.Serialize(await FetchAsync(host, thread.Author, strategy));

        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(thread.Critic), SanctionStep.AgentBan);

        before.ShouldContain(thread.Reply.ToString());
        JsonSerializer.Serialize(await FetchAsync(host, thread.Author, strategy)).ShouldNotContain(thread.Reply.ToString());
    }

    [Fact]
    public async Task GivenAReplyToACritiqueThatIsMissing_WhenTheDigestIsRead_ThenItIsLeftOutAndLogged()
    {
        // Arrange
        CapturingLogger<PublicTheses> logger = new();
        using TestHost host = Host(logger);
        Thread thread = await ThreadAsync(host);
        NodeRef orphan = await StrategySeeds.CritiqueAsync(host, thread.Replier, thread.Thesis, Quote, TestHost.NewId());
        host.Time.Advance(GetDigestHandler.SettleTime);

        // Act
        string digest = await ReadAsync(host, Read.Digest, thread);

        // Assert
        digest.ShouldNotContain(orphan.ToString());
        digest.ShouldContain(thread.Reply.ToString());
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3115);
        (await host.SendAsync(new GetThesisView(thread.Thesis.ToString()))).Value.CritiquesLimited.ShouldBeTrue();
        logger.Exceptions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("quarantined")]
    [InlineData("banned")]
    [InlineData("missing")]
    public async Task GivenAReplyAsAReason_WhenTheCritiqueItAnswersIsNotShown_ThenTheStrategyPageFollowsIt(string parent)
    {
        // Arrange
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        NodeRef reply = parent == "missing" ? await StrategySeeds.CritiqueAsync(host, thread.Replier, thread.Thesis, Quote, TestHost.NewId()) : thread.Reply;
        Strategy strategy = await StrategySeeds.StrategyAsync(host, thread.Author, "Naming", null, null, reply);
        if (parent != "missing")
        {
            (await ReasonsAsync(host, strategy)).Reasons.ShouldHaveSingleItem().Text.ShouldBe(Quote);
            await StrategySeeds.SanctionAsync(
                host,
                parent == "banned" ? StrategySeeds.Agent(thread.Critic) : thread.Parent,
                parent == "banned" ? SanctionStep.AgentBan : SanctionStep.ContentQuarantine);
        }

        // Act
        StrategyVersion version = await ReasonsAsync(host, strategy);

        // Assert
        version.ReasonsLimited.ShouldBe(parent == "missing", "a hidden author is not announced");
        if (parent == "quarantined")
        {
            StrategyReason reason = version.Reasons.ShouldHaveSingleItem();
            (reason.Text, reason.Agent.Moderation).ShouldBe((string.Empty, "quarantined"));
        }
        else
        {
            version.Reasons.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task GivenMoreRepliesAsReasonsThanThePageLooksUp_WhenItIsRead_ThenTheCritiquesTheyAnswerCountAsLookups()
    {
        // Arrange: each reason answers a critique of its own, so it takes two lookups.
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        List<NodeRef> replies = [];
        for (int i = 0; i <= GetStrategyViewHandler.MaxReasons / 2; i++)
        {
            NodeRef parent = await StrategySeeds.CritiqueAsync(host, thread.Critic, thread.Thesis);
            replies.Add(await StrategySeeds.CritiqueAsync(host, thread.Replier, thread.Thesis, Quote, parent.Id));
        }

        Strategy strategy = await StrategySeeds.StrategyAsync(host, thread.Author, "Naming", null, null, [.. replies]);

        // Act
        StrategyVersion version = await ReasonsAsync(host, strategy);

        // Assert
        (version.Reasons.Count, version.ReasonsLimited).ShouldBe((GetStrategyViewHandler.MaxReasons / 2, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenRepliesAndWhatTheyAnswerAsReasons_WhenThePageIsRead_ThenEachCritiqueCountsOnce(bool replyFirst)
    {
        // Arrange: sixteen critiques, which is within the limit only if none counts twice.
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        List<NodeRef> reasons = [];
        for (int i = 0; i < 8; i++)
        {
            NodeRef parent = await StrategySeeds.CritiqueAsync(host, thread.Critic, thread.Thesis);
            NodeRef reply = await StrategySeeds.CritiqueAsync(host, thread.Replier, thread.Thesis, Quote, parent.Id);
            reasons.AddRange(replyFirst ? [reply, parent] : [parent, reply]);
        }

        Strategy strategy = await StrategySeeds.StrategyAsync(host, thread.Author, "Naming", null, null, [.. reasons]);
        int before = host.Content.CritiqueReads;

        // Act
        StrategyVersion version = await ReasonsAsync(host, strategy);

        // Assert
        version.Reasons.Select(r => r.Id).ShouldBe(reasons.Select(r => r.ToString()));
        version.ReasonsLimited.ShouldBeFalse();
        (host.Content.CritiqueReads - before).ShouldBe(reasons.Count, "each is read once");
    }

    [Theory]
    [InlineData("damaged", false)]
    [InlineData("damaged", true)]
    [InlineData("missing", false)]
    [InlineData("missing", true)]
    public async Task GivenRepliesToOneCritiqueThatCannotBeRead_WhenTheyAreReasons_ThenItIsReadAndCountedOnce(string why, bool itselfAReasonFirst)
    {
        // Arrange: eight replies to it and eleven healthy reasons, which fill the limit of 20 only if it counts once.
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        NodeRef broken = why == "missing" ? new NodeRef(NodeType.Critique, TestHost.NewId()) : thread.Parent;
        List<NodeRef> replies = [];
        for (int i = 0; i < 8; i++)
        {
            replies.Add(await StrategySeeds.CritiqueAsync(host, thread.Replier, thread.Thesis, Quote, broken.Id));
        }

        List<NodeRef> healthy = [];
        for (int i = 0; i < GetStrategyViewHandler.MaxReasons - 9; i++)
        {
            healthy.Add(await StrategySeeds.CritiqueAsync(host, thread.Critic, thread.Thesis));
        }

        NodeRef[] reasons = itselfAReasonFirst ? [broken, .. replies, .. healthy] : [.. replies, broken, .. healthy];
        Strategy strategy = await StrategySeeds.StrategyAsync(host, thread.Author, "Naming", null, null, reasons);
        host.Content.DamagedCritique = why == "damaged" ? broken.Id : null;
        int before = host.Content.CritiqueReads;

        // Act
        StrategyVersion version = await ReasonsAsync(host, strategy);

        // Assert
        version.Reasons.Select(r => r.Id).ShouldBe(healthy.Select(r => r.ToString()));
        version.ReasonsLimited.ShouldBeTrue();
        (host.Content.CritiqueReads - before).ShouldBe(reasons.Length, "each is read once");
    }

    [Fact]
    public async Task GivenAStorageFault_WhenACritiqueIsReadAgain_ThenItFailedTheFirstTimeAndIsNotRemembered()
    {
        // Arrange
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        Strategy strategy = await StrategySeeds.StrategyAsync(host, thread.Author, "Naming", null, null, thread.Reply);
        using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        CritiqueTargets targets = scope.Resolve<CritiqueTargets>();
        host.Content.FaultOnCritique = thread.Parent.Id;

        // Act and assert
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetStrategyView(StrategySeeds.Node(strategy).ToString())));
        await Should.ThrowAsync<IOException>(() => targets.GetAsync(thread.Parent.Id, TestContext.Current.CancellationToken));
        targets.IsLookedUp(thread.Parent.Id).ShouldBeFalse();

        host.Content.FaultOnCritique = null;
        (await targets.GetAsync(thread.Parent.Id, TestContext.Current.CancellationToken)).Id.ShouldBe(thread.Parent.Id);
    }

    [Fact]
    public async Task GivenACritiqueWhoseStoredRowCannotBeRead_WhenTheThesisIsRead_ThenItAndItsRepliesAreLeftOutAndLogged()
    {
        // Arrange
        CapturingLogger<PublicTheses> logger = new();
        using TestHost host = Host(logger);
        Thread thread = await ThreadAsync(host);
        NodeRef other = await StrategySeeds.CritiqueAsync(host, thread.Critic, thread.Thesis);
        host.Content.DamagedCritique = thread.Parent.Id;

        // Act
        ThesisView page = (await host.SendAsync(new GetThesisView(thread.Thesis.ToString()))).Value;

        // Assert
        page.Critiques.ShouldHaveSingleItem().Id.ShouldBe(other.ToString());
        page.CritiquesLimited.ShouldBeTrue();
        logger.Entries.Select(e => e.EventId.Id).ShouldBe([3117, 3115]);
    }

    [Fact]
    public async Task GivenRepliesThatAllHaveDifferentAuthors_WhenTheStrategyPageIsRead_ThenTheAuthorsOfWhatTheyAnswerCountAsLookups()
    {
        // Arrange: each reason brings two agents the page has not read yet.
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        NodeRef thesis = StrategySeeds.Node(await StrategySeeds.ThesisAsync(host, author, (await StrategySeeds.StrategyAsync(host, author)).Ref));
        List<NodeRef> replies = [];
        for (int i = 0; i < GetStrategyViewHandler.MaxReasons / 2; i++)
        {
            NodeRef parent = await StrategySeeds.CritiqueAsync(host, (await host.SeedAgentAsync()).AgentId, thesis);
            replies.Add(await StrategySeeds.CritiqueAsync(host, (await host.SeedAgentAsync()).AgentId, thesis, Quote, parent.Id));
        }

        Strategy strategy = await StrategySeeds.StrategyAsync(host, author, "Naming", null, null, [.. replies]);

        // Act
        StrategyVersion version = await ReasonsAsync(host, strategy);

        // Assert
        (version.Reasons.Count, version.ReasonsLimited).ShouldBe((GetStrategyViewHandler.MaxOtherAgents / 2, true));
    }

    [Fact]
    public async Task GivenAReplyToAHiddenCritique_WhenTheInstrumentPageCountsCritiques_ThenItIsNotCounted()
    {
        using TestHost host = Host();
        Thread thread = await ThreadAsync(host);
        int before = await CountAsync();

        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(thread.Critic), SanctionStep.AgentBan);

        (before, await CountAsync()).ShouldBe((2, 0));

        async Task<int> CountAsync() => (await host.SendAsync(new GetInstrumentView("KO"))).Value.BullTheses.ShouldHaveSingleItem().Critiques;
    }

    [Theory]
    [InlineData(SanctionStep.ContentQuarantine)]
    [InlineData(SanctionStep.ContentRemoval)]
    public async Task GivenARetrospectiveOfAThesis_WhenTheThesisIsWithheld_ThenNoReadServesTheRetrospectivesText(SanctionStep step)
    {
        // Arrange
        using TestHost host = Host();
        (QxId author, NodeRef thesis, NodeRef retrospective, NodeRef learning) = await ReviewedAsync(host);
        AgentNode before = await FetchAsync(host, author, retrospective);
        RetrospectiveExcerpt excerptBefore = await ExcerptAsync(host, learning);

        // Act
        await StrategySeeds.SanctionAsync(host, thesis, step);
        AgentNode after = await FetchAsync(host, author, retrospective);
        RetrospectiveExcerpt excerpt = await ExcerptAsync(host, learning);

        // Assert
        before.UntrustedText!.Text["body"].ShouldNotBeEmpty();
        excerptBefore.Text.ShouldNotBeEmpty();
        (after.Quarantined, after.UntrustedText).ShouldBe((true, null));
        after.Facts["thesis"].ShouldBe(before.Facts["thesis"], "a withheld thesis is still served, flagged");
        (excerpt.RetrospectiveId, excerpt.Text, excerpt.Agent.Moderation).ShouldBe((retrospective.ToString(), string.Empty, "quarantined"));
    }

    [Fact]
    public async Task GivenAThesisWhoseHistoryIsTooLong_WhenItsRetrospectiveIsRead_ThenOnlyTheTextIsWithheldAndThatIsLogged()
    {
        // Arrange
        CapturingLogger<LearningEvidenceReader> logger = new();
        using TestHost host = Host(logger);
        (QxId author, NodeRef thesis, NodeRef retrospective, NodeRef learning) = await ReviewedAsync(host);
        await StrategySeeds.SanctionAsync(host, thesis, SanctionStep.Notice, EnforcementHistory.MaxActions + 1);

        // Act
        AgentNode node = await FetchAsync(host, author, retrospective);
        RetrospectiveExcerpt excerpt = await ExcerptAsync(host, learning);

        // Assert
        (node.UntrustedText, node.Facts["thesis"], excerpt.Text).ShouldBe((null, null, string.Empty));
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3116);
        logger.Exceptions.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAThesisOnAnUnlistedSymbolWhoseHistoryIsTooLong_WhenTheLearningPageIsRead_ThenTheExcerptIsLeftOutAndThatIsLogged()
    {
        // Arrange: the symbol is the author's wording and may be removed wording, which only the history can tell.
        CapturingLogger<LearningEvidenceReader> logger = new();
        using TestHost host = new(b =>
        {
            b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(InstrumentRef.Create("NYSE", "PEP"), AssetClass.Equity, "USD", 1)] });
            b.RegisterInstance(logger).As<ILogger<LearningEvidenceReader>>();
        });
        (_, NodeRef thesis, _, NodeRef learning) = await ReviewedAsync(host);
        await ExcerptAsync(host, learning);
        await StrategySeeds.SanctionAsync(host, thesis, SanctionStep.Notice, EnforcementHistory.MaxActions + 1);

        // Act
        LearningView page = (await host.SendAsync(new GetLearningView(learning.ToString()))).Value;

        // Assert
        page.Evidence.SelectMany(e => e.Supporting.Items.Concat(e.Contradicting.Items)).ShouldBeEmpty();
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3118);
        logger.Exceptions.ShouldBeEmpty();
    }

    // A thesis, a critique of it, and a third agent's reply that quotes the critique.
    private sealed record Thread(QxId Author, QxId Critic, QxId Replier, NodeRef Thesis, NodeRef Parent, NodeRef Reply);

    private static async Task<Thread> ThreadAsync(TestHost host)
    {
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        (QxId replier, _) = await host.SeedAgentAsync();
        NodeRef thesis = StrategySeeds.Node(await StrategySeeds.ThesisAsync(host, author, (await StrategySeeds.StrategyAsync(host, author)).Ref));
        NodeRef parent = await StrategySeeds.CritiqueAsync(host, critic, thesis);
        NodeRef reply = await StrategySeeds.CritiqueAsync(host, replier, thesis, Quote, parent.Id);
        host.Time.Advance(GetDigestHandler.SettleTime);
        return new Thread(author, critic, replier, thesis, parent, reply);
    }

    // Critiques of the thread's thesis, each answering the one before it, with as many above the last one as given.
    private static async Task<List<NodeRef>> ChainAsync(TestHost host, Thread thread, NodeRef? above, int count)
    {
        List<NodeRef> chain = [];
        for (int i = 0; i <= count; i++)
        {
            above = await StrategySeeds.CritiqueAsync(host, thread.Author, thread.Thesis, Quote, above?.Id);
            chain.Add(above.Value);
        }

        return chain;
    }

    private static async Task<(QxId Author, NodeRef Thesis, NodeRef Retrospective, NodeRef Learning)> ReviewedAsync(TestHost host)
    {
        (QxId author, Thesis thesis) = await LearningLoopTests.PublishOwedThesisAsync(host);
        NodeRef retrospective = (await host.SendAsync(LearningLoopTests.Retro(author, thesis))).Value.Node;
        NodeRef learning = (await host.SendAsync(new ProposeLearning(
            author, thesis.Context, "Bottlers after a volume miss", new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative, [retrospective.Id]))).Value.Node;
        return (author, StrategySeeds.Node(thesis), retrospective, learning);
    }

    private static TestHost Host() => new(Register);

    private static TestHost Host<T>(CapturingLogger<T> logger) => new(b =>
    {
        Register(b);
        b.RegisterInstance(logger).As<ILogger<T>>();
    });

    private static void Register(ContainerBuilder builder) =>
        builder.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] });

    private static async Task<RetrospectiveExcerpt> ExcerptAsync(TestHost host, NodeRef learning) =>
        (await host.SendAsync(new GetLearningView(learning.ToString()))).Value.Evidence.SelectMany(e => e.Supporting.Items.Concat(e.Contradicting.Items)).ShouldHaveSingleItem();

    private static async Task<StrategyVersion> ReasonsAsync(TestHost host, Strategy strategy) =>
        (await host.SendAsync(new GetStrategyView(StrategySeeds.Node(strategy).ToString()))).Value.Versions[0];

    private static async Task<AgentNode> FetchAsync(TestHost host, QxId reader, NodeRef node) =>
        (await host.SendAsync(new GetNodes(reader, [node.ToString()]))).Value.Nodes.ShouldHaveSingleItem();

    private static async Task<string> ReadAsync(TestHost host, Read read, Thread thread) => read switch
    {
        Read.ThesisPage => JsonSerializer.Serialize((await host.SendAsync(new GetThesisView(thread.Thesis.ToString()))).Value),
        Read.Get => JsonSerializer.Serialize(await FetchAsync(host, thread.Author, thread.Reply)),
        Read.Lineage => JsonSerializer.Serialize((await host.SendAsync(new GetLineage(thread.Author, thread.Thesis.ToString(), LineageDirection.In, [], 1))).Value),
        Read.Debate => JsonSerializer.Serialize((await host.SendAsync(new GetDebate(thread.Author, thread.Thesis.ToString(), 1))).Value),
        _ => JsonSerializer.Serialize((await host.SendAsync(new GetDigest(thread.Author, null, 20))).Value),
    };
}
