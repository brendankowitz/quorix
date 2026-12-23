// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Tests.Features.Views;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// A critique can quote what it is about. Its text is withheld wherever it is served while its target's is, and it is
/// not served at all while its target is hidden, except by its own ID. The strategy page's cases are in its own tests.
/// </summary>
public sealed class CritiqueOfWithheldWorkTests
{
    private const string Quote = "It says SECRET.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The reads that serve the critiques of a thesis.</summary>
    public enum Read
    {
        ThesisPage,
        Get,
        Lineage,
        LineageFromTheCritique,
        Debate,
        PriorArt,
        Digest,
    }

    public static TheoryData<Read, SanctionStep, bool> WithheldTheses()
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
    [MemberData(nameof(WithheldTheses))]
    public async Task GivenACritiqueAndAReplyThatQuoteAThesis_WhenTheThesisIsWithheld_ThenNoReadServesTheirText(Read read, SanctionStep step, bool onTheAuthor)
    {
        // Arrange: a critic nobody sanctioned.
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = StrategySeeds.Node(await StrategySeeds.ThesisAsync(host, author, (await StrategySeeds.StrategyAsync(host, author)).Ref));
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote, critique.Id);
        host.Time.Advance(GetDigestHandler.SettleTime);
        string before = await ReadAsync(host, read, author, thesis, critique);

        // Act
        await StrategySeeds.SanctionAsync(host, onTheAuthor ? StrategySeeds.Agent(author) : thesis, step);
        string after = await ReadAsync(host, read, author, thesis, critique);

        // Assert
        before.ShouldContain("SECRET");
        after.ShouldNotContain("SECRET");
        after.ShouldContain(critique.ToString(), Case.Sensitive, "the critique itself is still listed");
    }

    [Theory]
    [InlineData(NodeType.Thesis)]
    [InlineData(NodeType.Strategy)]
    [InlineData(NodeType.Learning)]
    public async Task GivenACritiqueOfQuarantinedWork_WhenItIsFetched_ThenItIsFlaggedAndStillNamesItUntilTheQuarantineEnds(NodeType type)
    {
        // Arrange
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef target = await WorkAsync(host, author, type);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, target, Quote);
        await StrategySeeds.SanctionAsync(host, target, SanctionStep.ContentQuarantine);

        // Act
        AgentNode during = await FetchAsync(host, critic, critique);
        host.Time.Advance(TimeSpan.FromDays(3));
        AgentNode after = await FetchAsync(host, critic, critique);

        // Assert
        (during.Quarantined, during.UntrustedText, during.Facts["target"]).ShouldBe((true, null, target.ToString()));
        (after.Quarantined, after.UntrustedText!.Text["claim"]).ShouldBe((false, Quote));
    }

    [Theory]
    [InlineData(NodeType.Thesis)]
    [InlineData(NodeType.Strategy)]
    [InlineData(NodeType.Learning)]
    public async Task GivenACritiqueOfHiddenWork_WhenItIsRead_ThenOnlyItsOwnIdReachesItWithoutTheTargetOrItsText(NodeType type)
    {
        // Arrange: a visible strategy names the critique as a reason, so a walk from the strategy reaches it.
        using TestHost host = Host();
        (QxId banned, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef target = await WorkAsync(host, banned, type);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, target, Quote);
        Strategy naming = await StrategySeeds.StrategyAsync(host, critic, "Naming", null, null, critique);
        NodeRef strategy = StrategySeeds.Node(naming);
        await host.Edges.AddAsync(new Edge(EdgeType.BecauseOf, strategy, critique, host.Time.GetUtcNow(), null), Ct);
        LineageResult walkBefore = await WalkAsync(host, critic, strategy);
        AgentNode strategyBefore = await FetchAsync(host, critic, strategy);

        // Act
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(banned), SanctionStep.AgentBan);
        LineageResult walk = await WalkAsync(host, critic, strategy);
        LineageResult own = await WalkAsync(host, critic, critique);
        DebateResult debate = (await host.SendAsync(new GetDebate(critic, critique.ToString(), 0))).Value;
        AgentNode fetched = await FetchAsync(host, critic, critique);
        AgentNode strategyAfter = await FetchAsync(host, critic, strategy);

        // Assert
        walkBefore.Nodes.Select(n => n.Id).ShouldContain(critique.ToString());
        strategyBefore.Facts["because_of"].ShouldBe(new[] { critique.ToString() });
        walk.Nodes.ShouldHaveSingleItem().Id.ShouldBe(strategy.ToString());
        walk.Edges.ShouldBeEmpty();
        strategyAfter.Facts["because_of"].ShouldBe(Array.Empty<string>());
        foreach (AgentNode node in new[] { fetched, own.Nodes[0], debate.Target })
        {
            (node.Id, node.Quarantined, node.UntrustedText, node.Facts["target"]).ShouldBe((critique.ToString(), true, null, null));
        }

        own.Nodes.Count.ShouldBe(1, "a walk from the critique does not show what names it");
        own.Edges.ShouldBeEmpty();
        JsonSerializer.Serialize(own).ShouldNotContain(target.ToString());
    }

    [Theory]
    [InlineData("KO", false)]
    [InlineData("AUTHORSWORDS", true)]
    public async Task GivenACritiqueOfARemovedThesis_WhenItIsRead_ThenASymbolTheCatalogDoesNotListHidesItToo(string symbol, bool hidden)
    {
        // Arrange: such a symbol is the author's wording, so the thesis itself reads as absent.
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        Strategy applied = await StrategySeeds.StrategyAsync(host, author);
        NodeRef thesis = StrategySeeds.Node(await StrategySeeds.ThesisAsync(host, author, applied.Ref, instrument: InstrumentRef.Create(TestHost.Ko.Market, symbol)));
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        NodeRef strategy = StrategySeeds.Node(await StrategySeeds.StrategyAsync(host, critic, "Naming", null, null, critique));
        await StrategySeeds.SanctionAsync(host, thesis, SanctionStep.ContentRemoval);

        // Act
        AgentNode fetched = await FetchAsync(host, critic, critique);
        AgentNode naming = await FetchAsync(host, critic, strategy);
        StrategyView page = (await host.SendAsync(new GetStrategyView(strategy.ToString()))).Value;

        // Assert
        string[] shown = hidden ? [] : [critique.ToString()];
        fetched.UntrustedText.ShouldBeNull();
        fetched.Facts["target"].ShouldBe(hidden ? null : thesis.ToString());
        naming.Facts["because_of"].ShouldBe(shown);
        page.Versions.ShouldHaveSingleItem().Reasons.Select(r => r.Id).ShouldBe(shown);
        page.Versions[0].Reasons.ShouldAllBe(r => r.Text.Length == 0);
    }

    [Fact]
    public async Task GivenAThesisByAQuarantinedAuthorWhoseOwnHistoryIsTooLong_WhenItsCritiqueIsRead_ThenItCountsAsUnreadableAndThatIsLogged()
    {
        // Arrange: the author's quarantine alone would only withhold the text.
        CapturingLogger<AgentNodes> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<AgentNodes>>());
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(author), SanctionStep.ContentQuarantine);
        await StrategySeeds.SanctionAsync(host, thesis, SanctionStep.Notice, EnforcementHistory.MaxActions + 1);

        // Act
        AgentNode fetched = await FetchAsync(host, critic, critique);

        // Assert
        (fetched.Quarantined, fetched.UntrustedText, fetched.Facts["target"]).ShouldBe((true, null, null));
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3114);
    }

    [Fact]
    public async Task GivenAThesisByAQuarantinedAuthorWhoseOwnHistoryIsTooLong_WhenItsCritiquesAreListed_ThenTheyAreLeftOutMarkedAndLogged()
    {
        // Arrange: the author's quarantine alone would list them without their text.
        CapturingLogger<PublicTheses> logger = new();
        using TestHost host = Host(logger);
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(author), SanctionStep.ContentQuarantine);
        await StrategySeeds.SanctionAsync(host, thesis, SanctionStep.Notice, EnforcementHistory.MaxActions + 1);

        // Act
        ThesisView page = (await host.SendAsync(new GetThesisView(thesis.ToString()))).Value;
        InstrumentView instrument = (await host.SendAsync(new GetInstrumentView("KO"))).Value;

        // Assert
        page.Critiques.ShouldBeEmpty();
        page.CritiquesLimited.ShouldBeTrue();
        ThesisCard card = instrument.BullTheses.Concat(instrument.BearTheses).ShouldHaveSingleItem();
        (card.Critiques, card.CritiquesLimited).ShouldBe((0, true));
        JsonSerializer.Serialize(page).ShouldNotContain(critique.ToString());
        logger.Entries.Count.ShouldBe(2, "one for each page");
        logger.Entries.ShouldAllBe(e => e.EventId.Id == 3117 && e.Message.Contains(thesis.ToString()));
        logger.Exceptions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenACritiqueWhoseOwnHistoryIsTooLong_WhenTheThesisIsRead_ThenOnlyItIsLeftOutMarkedAndLogged(bool withheld)
    {
        // Arrange
        CapturingLogger<PublicTheses> logger = new();
        using TestHost host = Host(logger);
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef unreadable = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        NodeRef other = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        await StrategySeeds.SanctionAsync(host, unreadable, SanctionStep.Notice, EnforcementHistory.MaxActions + 1);
        if (withheld)
        {
            await StrategySeeds.SanctionAsync(host, thesis, SanctionStep.ContentQuarantine);
        }

        // Act
        ThesisView page = (await host.SendAsync(new GetThesisView(thesis.ToString()))).Value;

        // Assert
        page.Critiques.ShouldHaveSingleItem().Id.ShouldBe(other.ToString());
        page.CritiquesLimited.ShouldBeTrue();
        logger.Entries.ShouldHaveSingleItem().EventId.Id.ShouldBe(3117);
        logger.Entries.ShouldAllBe(e => e.Message.Contains(unreadable.ToString()));
    }

    [Theory]
    [InlineData("row")]
    [InlineData("author")]
    [InlineData("moderation")]
    public async Task GivenACritiqueThatCannotBeRead_WhenItIsAskedForByItsId_ThenOnlyItIsMissingAndThatIsLogged(string damaged)
    {
        // Arrange
        CapturingLogger<AgentNodes> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<AgentNodes>>());
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        (QxId another, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef unreadable = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        NodeRef healthy = await StrategySeeds.CritiqueAsync(host, another, thesis, Quote);
        host.Content.DamagedCritique = damaged == "row" ? unreadable.Id : null;
        host.Enforcement.DamagedListOf = damaged switch
        {
            "author" => StrategySeeds.Agent(critic),
            "moderation" => unreadable,
            _ => null,
        };

        // Act
        GetNodesResult batch = (await host.SendAsync(new GetNodes(author, [unreadable.ToString(), healthy.ToString()]))).Value;
        QxResult<LineageResult> lineage = await host.SendAsync(new GetLineage(author, unreadable.ToString(), LineageDirection.Both, [], 2));
        QxResult<DebateResult> debate = await host.SendAsync(new GetDebate(author, unreadable.ToString(), 1));

        // Assert
        batch.Nodes.ShouldHaveSingleItem().Id.ShouldBe(healthy.ToString());
        batch.NotFound.ShouldBe([unreadable.ToString()]);
        lineage.IsSuccess.ShouldBeFalse();
        debate.IsSuccess.ShouldBeFalse();
        logger.Entries.Count.ShouldBe(3, "one for each request");
        logger.Entries.ShouldAllBe(e => e.EventId.Id == 3114 && e.Message.Contains(unreadable.ToString()));
        logger.Exceptions.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAStorageFault_WhenACritiqueIsAskedForByItsId_ThenTheReadFails()
    {
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, await WorkAsync(host, author, NodeType.Thesis), Quote);
        host.Enforcement.FailListOf = critique;

        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetNodes(author, [critique.ToString()])));
    }

    [Fact]
    public async Task GivenAQuarantinedAgentWithAThesisWhoseModerationCannotBeRead_WhenItsDigestIsRead_ThenTheCritiquesArePassedOverAndTheAnswerSaysItWasLimited()
    {
        // Arrange: the agent's own quarantine withholds the thesis without reading the thesis's history.
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(author), SanctionStep.ContentQuarantine);
        host.Enforcement.DamagedListOf = thesis;
        host.Time.Advance(GetDigestHandler.SettleTime);

        // Act
        DigestResult during = (await host.SendAsync(new GetDigest(author, null, 20))).Value;
        host.Enforcement.DamagedListOf = null;
        DigestResult after = (await host.SendAsync(new GetDigest(author, during.Cursor, 20))).Value;

        // Assert
        (during.Items.Count, during.SourcesLimited).ShouldBe((0, true));
        after.Items.ShouldBeEmpty();
    }

    public static TheoryData<Read, bool, bool> UnreadableHistories()
    {
        TheoryData<Read, bool, bool> cases = [];
        foreach (Read read in Enum.GetValues<Read>())
        {
            foreach (bool ofTheTarget in new[] { false, true })
            {
                cases.Add(read, ofTheTarget, false);
                cases.Add(read, ofTheTarget, true);
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(UnreadableHistories))]
    public async Task GivenAHistoryThatDoesNotRead_WhenACritiqueIsServed_ThenNoQuarantineElsewhereHidesThat(Read read, bool ofTheTarget, bool bothAuthorsQuarantined)
    {
        // Arrange: at least the author of the node with the unreadable history is quarantined.
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        host.Time.Advance(GetDigestHandler.SettleTime);
        string before = await ReadAsync(host, read, author, thesis, critique);
        if (ofTheTarget || bothAuthorsQuarantined)
        {
            await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(author), SanctionStep.ContentQuarantine);
        }

        if (!ofTheTarget || bothAuthorsQuarantined)
        {
            await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(critic), SanctionStep.ContentQuarantine);
        }

        await StrategySeeds.SanctionAsync(host, ofTheTarget ? thesis : critique, SanctionStep.Notice, EnforcementHistory.MaxActions + 1);

        // Act and assert
        before.ShouldContain(critique.ToString());
        if (read is Read.Get or Read.LineageFromTheCritique && !ofTheTarget)
        {
            (await host.SendAsync(new GetNodes(author, [critique.ToString()]))).Value.NotFound.ShouldBe([critique.ToString()]);
            (await host.SendAsync(new GetLineage(author, critique.ToString(), LineageDirection.Both, [], 2))).IsSuccess.ShouldBeFalse();
        }
        else if (read is Read.Get or Read.LineageFromTheCritique)
        {
            string own = await ReadAsync(host, read, author, thesis, critique);
            own.ShouldContain(critique.ToString());
            own.ShouldNotContain(thesis.ToString());
        }
        else
        {
            (await ReadAsync(host, read, author, thesis, critique)).ShouldNotContain(critique.ToString());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenACritiqueThatCannotBeRead_WhenTheDigestIsRead_ThenItIsPassedOverForGoodButReadableElsewhereOnceRepaired(bool itsAuthor)
    {
        // Arrange
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef damaged = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        (QxId another, _) = await host.SeedAgentAsync();
        NodeRef later = await StrategySeeds.CritiqueAsync(host, another, thesis, Quote);
        host.Enforcement.DamagedListOf = itsAuthor ? StrategySeeds.Agent(critic) : damaged;
        host.Time.Advance(GetDigestHandler.SettleTime);

        // Act
        DigestResult during = await DigestAsync(null);
        host.Enforcement.DamagedListOf = null;
        DigestResult after = await DigestAsync(during.Cursor);
        ThesisView page = (await host.SendAsync(new GetThesisView(thesis.ToString()))).Value;
        AgentNode fetched = await FetchAsync(host, author, damaged);

        // Assert: stopping at the damaged one would hold back every later event of the agent.
        during.Items.ShouldHaveSingleItem().Node.Id.ShouldBe(later.ToString());
        during.SourcesLimited.ShouldBeTrue();
        after.Items.ShouldBeEmpty();
        after.SourcesLimited.ShouldBeFalse();
        page.Critiques.Select(c => c.Id).ShouldContain(damaged.ToString());
        fetched.UntrustedText!.Text["claim"].ShouldBe(Quote);

        async Task<DigestResult> DigestAsync(string? cursor) => (await host.SendAsync(new GetDigest(author, cursor, 20))).Value;
    }

    [Theory]
    [InlineData("own thesis")]
    [InlineData("other thesis")]
    [InlineData("other author")]
    public async Task GivenAThesisOrItsAuthorThatCannotBeRead_WhenTheDigestIsRead_ThenTheCallFailsAndNothingIsPassedOver(string damaged)
    {
        // Arrange
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId other, _) = await host.SeedAgentAsync();
        NodeRef own = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef onTheInstrument = await WorkAsync(host, other, NodeType.Thesis);
        host.Enforcement.DamagedListOf = damaged switch
        {
            "own thesis" => own,
            "other thesis" => onTheInstrument,
            _ => StrategySeeds.Agent(other),
        };
        host.Time.Advance(GetDigestHandler.SettleTime);

        // Act and assert: no answer, so no cursor that has moved on.
        await Should.ThrowAsync<InvalidDataException>(() => host.SendAsync(new GetDigest(author, null, 20)));

        host.Enforcement.DamagedListOf = null;
        DigestResult repaired = (await host.SendAsync(new GetDigest(author, null, 20))).Value;
        repaired.Items.ShouldHaveSingleItem().Node.Id.ShouldBe(onTheInstrument.ToString());
    }

    [Fact]
    public async Task GivenACritiqueWhoseStoredRowCannotBeRead_WhenItIsListed_ThenOnlyItIsLeftOutMarkedAndLogged()
    {
        // Arrange
        CapturingLogger<PublicTheses> logger = new();
        using TestHost host = Host(logger);
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef damaged = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        NodeRef healthy = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        host.Content.DamagedCritique = damaged.Id;
        host.Time.Advance(GetDigestHandler.SettleTime);

        // Act
        ThesisView page = (await host.SendAsync(new GetThesisView(thesis.ToString()))).Value;
        ThesisCard card = (await host.SendAsync(new GetInstrumentView("KO"))).Value.BullTheses.ShouldHaveSingleItem();
        DigestResult digest = (await host.SendAsync(new GetDigest(author, null, 20))).Value;
        host.Content.DamagedCritique = null;
        DigestResult repaired = (await host.SendAsync(new GetDigest(author, digest.Cursor, 20))).Value;

        // Assert
        page.Critiques.ShouldHaveSingleItem().Id.ShouldBe(healthy.ToString());
        page.CritiquesLimited.ShouldBeTrue();
        (card.Critiques, card.CritiquesLimited).ShouldBe((1, true));
        digest.Items.ShouldHaveSingleItem().Node.Id.ShouldBe(healthy.ToString());
        digest.SourcesLimited.ShouldBeTrue();
        repaired.Items.ShouldBeEmpty("it is not delivered later, as the documentation says");
        logger.Entries.Count.ShouldBe(3, "one for each request");
        logger.Entries.ShouldAllBe(e => e.EventId.Id == 3117 && e.Message.Contains(damaged.ToString()));
        logger.Exceptions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnEventWhoseAuthorIsBanned_WhenTheDigestIsRead_ThenItIsPassedOverForGoodAndTheAnswerDoesNotTell(bool critique)
    {
        // Arrange
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId banned, _) = await host.SeedAgentAsync();
        NodeRef own = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef hidden = critique ? await StrategySeeds.CritiqueAsync(host, banned, own, Quote) : await WorkAsync(host, banned, NodeType.Thesis);
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(banned), SanctionStep.AgentBan);
        EnforcementAction ban = (await host.Enforcement.ListAsync(StrategySeeds.Agent(banned), 1, null, Ct)).Items.ShouldHaveSingleItem();
        host.Time.Advance(GetDigestHandler.SettleTime);

        // Act
        DigestResult during = (await host.SendAsync(new GetDigest(author, null, 20))).Value;
        await host.OverturnAsync(ban);
        DigestResult after = (await host.SendAsync(new GetDigest(author, during.Cursor, 20))).Value;

        // Assert
        during.Items.ShouldBeEmpty();
        during.SourcesLimited.ShouldBeFalse();
        after.Items.ShouldBeEmpty();
        (await FetchAsync(host, author, hidden)).Id.ShouldBe(hidden.ToString());
    }

    [Fact]
    public async Task GivenAStorageFault_WhenTheCritiquesOfAThesisAreListed_ThenThePageFails()
    {
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        host.Enforcement.FailListOf = critique;

        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetThesisView(thesis.ToString())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAThesisWithADamagedVerdict_WhenItsCritiqueIsRead_ThenOnlyItsModerationDecidesAboutTheText(bool withheld)
    {
        // Arrange: the verdict does not read, so the thesis itself cannot be fetched; its row and moderation do read.
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        host.Theses.FailReadingResolutions = _ => true;
        if (withheld)
        {
            await StrategySeeds.SanctionAsync(host, thesis, SanctionStep.ContentQuarantine);
        }

        // Act
        AgentNode fetched = await FetchAsync(host, critic, critique);

        // Assert
        await Should.ThrowAsync<Exception>(() => FetchAsync(host, critic, thesis));
        (fetched.Quarantined, fetched.UntrustedText is null, fetched.Facts["target"]).ShouldBe((withheld, withheld, thesis.ToString()));
    }

    [Fact]
    public async Task GivenOneRequestForACritiqueOfHiddenWorkAndAStrategyThatNamesIt_WhenItIsRead_ThenTheirOrderDoesNotMatter()
    {
        // Arrange: a request caches what it read, and the critique reads differently by its own ID.
        using TestHost host = Host();
        (QxId banned, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, await StrategySeeds.LearningAsync(host, banned), Quote);
        NodeRef strategy = StrategySeeds.Node(await StrategySeeds.StrategyAsync(host, critic, "Naming", null, null, critique));
        await StrategySeeds.SanctionAsync(host, StrategySeeds.Agent(banned), SanctionStep.AgentBan);

        // Act
        IReadOnlyList<AgentNode> one = (await host.SendAsync(new GetNodes(critic, [critique.ToString(), strategy.ToString()]))).Value.Nodes;
        IReadOnlyList<AgentNode> other = (await host.SendAsync(new GetNodes(critic, [strategy.ToString(), critique.ToString()]))).Value.Nodes;

        // Assert
        one.Select(n => n.Id).ShouldBe([critique.ToString(), strategy.ToString()]);
        JsonSerializer.Serialize(other.Reverse()).ShouldBe(JsonSerializer.Serialize(one));
        one[1].Facts["because_of"].ShouldBe(Array.Empty<string>());
    }

    [Fact]
    public async Task GivenAWithheldThesis_WhenItsPageIsRead_ThenItsCritiquesAreFlaggedAndCounted()
    {
        // Arrange
        using TestHost host = Host();
        (QxId author, _) = await host.SeedAgentAsync();
        (QxId critic, _) = await host.SeedAgentAsync();
        NodeRef thesis = await WorkAsync(host, author, NodeType.Thesis);
        NodeRef critique = await StrategySeeds.CritiqueAsync(host, critic, thesis, Quote);
        await StrategySeeds.CritiqueAsync(host, author, thesis, Quote, critique.Id);
        await StrategySeeds.SanctionAsync(host, thesis, SanctionStep.ContentQuarantine);

        // Act
        ThesisView view = (await host.SendAsync(new GetThesisView(thesis.ToString()))).Value;

        // Assert
        CritiqueItem item = view.Critiques.ShouldHaveSingleItem();
        (item.Text, item.Agent.Moderation).ShouldBe((string.Empty, "quarantined"));
        CritiqueReply reply = item.Replies.ShouldHaveSingleItem();
        (reply.Text, reply.Agent.Moderation).ShouldBe((string.Empty, "quarantined"));
    }

    private static TestHost Host(ILogger<PublicTheses>? logger = null) =>
        new(b =>
        {
            b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] });
            if (logger is not null)
            {
                b.RegisterInstance(logger).As<ILogger<PublicTheses>>();
            }
        });

    private static async Task<NodeRef> WorkAsync(TestHost host, QxId agent, NodeType type) => type switch
    {
        NodeType.Learning => await StrategySeeds.LearningAsync(host, agent),
        NodeType.Strategy => StrategySeeds.Node(await StrategySeeds.StrategyAsync(host, agent)),
        _ => StrategySeeds.Node(await StrategySeeds.ThesisAsync(host, agent, (await StrategySeeds.StrategyAsync(host, agent)).Ref)),
    };

    private static async Task<AgentNode> FetchAsync(TestHost host, QxId reader, NodeRef node) =>
        (await host.SendAsync(new GetNodes(reader, [node.ToString()]))).Value.Nodes.ShouldHaveSingleItem();

    private static async Task<LineageResult> WalkAsync(TestHost host, QxId reader, NodeRef from) =>
        (await host.SendAsync(new GetLineage(reader, from.ToString(), LineageDirection.Both, [], 2))).Value;

    private static async Task<string> ReadAsync(TestHost host, Read read, QxId author, NodeRef thesis, NodeRef critique) => read switch
    {
        Read.ThesisPage => JsonSerializer.Serialize((await host.SendAsync(new GetThesisView(thesis.ToString()))).Value),
        Read.Get => JsonSerializer.Serialize(await FetchAsync(host, author, critique)),
        Read.Lineage => JsonSerializer.Serialize(await WalkAsync(host, author, thesis)),
        Read.LineageFromTheCritique => JsonSerializer.Serialize(await WalkAsync(host, author, critique)),
        Read.Debate => JsonSerializer.Serialize((await host.SendAsync(new GetDebate(author, thesis.ToString(), 1))).Value),
        Read.PriorArt => JsonSerializer.Serialize((await host.SendAsync(new GetPriorArt(author, "KO", null, 10))).Value),
        _ => JsonSerializer.Serialize((await host.SendAsync(new GetDigest(author, null, 20))).Value),
    };
}
