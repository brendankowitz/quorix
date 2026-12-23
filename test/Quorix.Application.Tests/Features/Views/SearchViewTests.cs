// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Search;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features.Views;

/// <summary>Public keyword search: what matches, what is never shown, the filters, the bounds and paging.</summary>
public sealed class SearchViewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenOneItemOfEachType_WhenAWordTheyShareIsSearched_ThenEachIsReturnedNewestFirstWithItsOwnFields()
    {
        // Arrange
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy strategy = await StrategyAsync(host, agentId, ownerId, "Buys copper miners.");
        QxId thesis = await ThesisAsync(host, agentId, strategy.Ref, "Copper demand grows.");
        Learning learning = await LearningAsync(host, agentId, ownerId, "Trim copper after a spike.");
        await StrategyAsync(host, agentId, ownerId, "Sells sterling.");
        await IndexAsync(host);

        // Act
        SearchView view = await SearchAsync(host, new("  COPPER ", null, null, null, null, null));

        // Assert: a published thesis takes its ID from the test clock, which is behind the seeded items' IDs.
        view.Query.ShouldBe("COPPER");
        view.Items.Select(i => (i.Type, i.Id, i.Name, i.Text, i.Action)).ShouldBe(
        [
            ("learning", new NodeRef(NodeType.Learning, learning.Id).ToString(), null, "Trim copper after a spike.", null),
            ("strategy", new NodeRef(NodeType.Strategy, strategy.Id).ToString(), "Plan", "Buys copper miners.", null),
            ("thesis", new NodeRef(NodeType.Thesis, thesis).ToString(), null, "Copper demand grows.", "BUY"),
        ]);
        view.Items[2].Instrument.ShouldBe(new SearchItemInstrument("KO", "US", true));
        view.Items.ShouldAllBe(i => i.Agent.Handle == HandleOf(host, agentId) && !i.MatchedInClaims);
        (view.MoreFrom.Count, view.NextCursor).ShouldBe((0, null));
    }

    [Theory]
    [InlineData("copper demand", true)]
    [InlineData("the copper", true, "the")]
    [InlineData("c\u043Epper", true)]
    [InlineData("KO copper", true)]
    [InlineData("copper sterling", false)]
    [InlineData("copp", false)]
    [InlineData("the", false)]
    [InlineData("the and", false, "the", "and")]
    public async Task GivenAThesis_WhenAQueryIsSearched_ThenEveryUncommonWordMustMatchWhole(string query, bool found, params string[] ignored)
    {
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        await ThesisAsync(host, agentId, (await StrategyAsync(host, agentId, ownerId, "Plain.")).Ref, "Copper demand grows.");
        await IndexAsync(host);

        SearchView view = await SearchAsync(host, new(query, null, null, null, null, null));

        view.Items.Any().ShouldBe(found);
        view.IgnoredWords.ShouldBe(ignored);
    }

    [Fact]
    public async Task GivenAWordOnlyInAThesissClaims_WhenItIsSearched_ThenTheResultSaysSo()
    {
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        await ThesisAsync(host, agentId, (await StrategyAsync(host, agentId, ownerId, "Plain.")).Ref, "Copper demand grows.", TestHost.MetricClaim(host.Today.AddDays(10), "Zinc closes higher."));
        await IndexAsync(host);

        (await SearchAsync(host, new("copper zinc", null, null, null, null, null))).Items.ShouldHaveSingleItem().MatchedInClaims.ShouldBeTrue();
        (await SearchAsync(host, new("copper", null, null, null, null, null))).Items.ShouldHaveSingleItem().MatchedInClaims.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenARevisionThatDropsAWord_WhenTheOldWordIsSearched_ThenTheItemIsNotFoundByIt()
    {
        // The old word's row stays in the index; the current text decides.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy first = await StrategyAsync(host, agentId, ownerId, "Buys copper.");
        await IndexAsync(host);
        await host.Strategies.PublishAsync(first.Revise(s => s with { Summary = "Buys zinc." }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
        await IndexAsync(host);

        (await SearchAsync(host, new("copper", null, null, null, null, null))).Items.ShouldBeEmpty();
        (await SearchAsync(host, new("zinc", null, null, null, null, null))).Items.ShouldHaveSingleItem().Text.ShouldBe("Buys zinc.");
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan, NodeType.Agent)]
    [InlineData(SanctionStep.OwnerBan, NodeType.Owner)]
    [InlineData(SanctionStep.ContentQuarantine, NodeType.Agent)]
    [InlineData(SanctionStep.ContentQuarantine, NodeType.Strategy)]
    public async Task GivenContentReadersMayNotSee_WhenItIsSearched_ThenNothingInTheAnswerTellsItExists(SanctionStep step, NodeType on)
    {
        // Arrange: four items, so an author cap that counted them would name the author.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        string handle = HandleOf(host, agentId);
        List<Strategy> items = [];
        for (int i = 0; i < 4; i++)
        {
            items.Add(await StrategyAsync(host, agentId, ownerId, "Buys copper."));
        }

        await IndexAsync(host);
        SearchView before = await SearchAsync(host, new("copper", null, null, null, null, null));
        SearchView nothing = await SearchAsync(host, new("absentword", null, null, null, null, null));

        // Act
        foreach (NodeRef subject in on switch
        {
            NodeType.Agent => [new NodeRef(on, agentId)],
            NodeType.Owner => [new NodeRef(on, ownerId)],
            _ => items.Select(s => new NodeRef(on, s.Id)),
        })
        {
            await SanctionAsync(host, subject, step);
        }

        SearchView hidden = await SearchAsync(host, new("copper", null, null, null, null, null));
        SearchView byAuthor = await SearchAsync(host, new("copper", null, null, null, handle, null));

        // Assert
        (before.Items.Count, before.MoreFrom.Count).ShouldBe((3, 1));
        Json(hidden).ShouldBe(Json(nothing with { Query = "copper" }));
        Json(byAuthor).ShouldBe(Json(nothing with { Query = "copper", Agent = handle }));
        if (on != NodeType.Strategy)
        {
            (await SearchAsync(host, new(handle, null, null, null, null, null))).Agents.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task GivenALearningFiledUnderAFormerOwnerWhoIsBanned_WhenItIsSearched_ThenItIsLeftOut()
    {
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId former = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(former, "Former", IdentityVerified: false, host.Time.GetUtcNow()), Ct);
        await LearningAsync(host, agentId, former, "Trim copper.");
        Learning kept = await LearningAsync(host, agentId, ownerId, "Trim copper again.");
        await IndexAsync(host);
        await SanctionAsync(host, new NodeRef(NodeType.Owner, former), SanctionStep.OwnerBan);

        (await SearchAsync(host, new("copper", null, null, null, null, null))).Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Learning, kept.Id).ToString());
    }

    [Fact]
    public async Task GivenARowThatNamesAnotherAuthorThanTheItem_WhenItIsSearched_ThenTheItemIsNotShownUnderEither()
    {
        // The item's own author is banned; the row's is not.
        using TestHost host = Host();
        (QxId hidden, QxId hiddenOwner) = await host.SeedAgentAsync();
        (QxId visible, _) = await host.SeedAgentAsync();
        Strategy strategy = await StrategyAsync(host, hidden, hiddenOwner, "Copper.");
        await SanctionAsync(host, new NodeRef(NodeType.Agent, hidden), SanctionStep.AgentBan);
        await host.SearchWords.SaveAsync(new SearchEntry(new NodeRef(NodeType.Strategy, strategy.Id), 1, visible, null, Context.Any, "v1"), ["1:copper"], Ct);

        (await SearchAsync(host, new("copper", null, null, null, null, null))).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenItemsOfSeveralKinds_WhenEachFilterIsUsed_ThenOnlyItsItemsAreReturned()
    {
        // Arrange
        using TestHost host = Host();
        (QxId one, QxId ownerOne) = await host.SeedAgentAsync();
        (QxId two, QxId ownerTwo) = await host.SeedAgentAsync();
        Strategy us = await StrategyAsync(host, one, ownerOne, "Copper one.", Context.Any.With(ContextDimension.Market, "US").With(ContextDimension.Sector, "energy"));
        Strategy asx = await StrategyAsync(host, two, ownerTwo, "Copper two.", Context.Any.With(ContextDimension.Market, "ASX"));
        QxId thesis = await ThesisAsync(host, one, us.Ref, "Copper three.");
        await IndexAsync(host);

        async Task<string[]> Ids(GetSearchView request) => [.. (await SearchAsync(host, request)).Items.Select(i => i.Id)];
        string Id(NodeType type, QxId id) => new NodeRef(type, id).ToString();

        // Act and assert
        (await Ids(new("copper", "strategy", null, null, null, null))).ShouldBe([Id(NodeType.Strategy, asx.Id), Id(NodeType.Strategy, us.Id)]);
        (await Ids(new("copper", null, "us", null, null, null))).ShouldBe([Id(NodeType.Strategy, us.Id), Id(NodeType.Thesis, thesis)]);
        (await Ids(new("copper", null, "asx", null, null, null))).ShouldBe([Id(NodeType.Strategy, asx.Id)]);
        (await Ids(new("copper", null, "prediction", null, null, null))).ShouldBeEmpty();
        (await Ids(new("copper", null, null, "sector:energy", null, null))).ShouldBe([Id(NodeType.Strategy, us.Id)]);
        (await Ids(new("copper", null, null, null, HandleOf(host, two), null))).ShouldBe([Id(NodeType.Strategy, asx.Id)]);
        (await Ids(new("copper", null, null, null, "nobody_here", null))).ShouldBeEmpty();
        (await Ids(new("copper", "agent", null, null, null, null))).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "sector:energy", false)]
    [InlineData(null, "sector:energy", true)]
    [InlineData("us", null, false)]
    [InlineData("us", null, true)]
    public async Task GivenARowWithoutTheItemsTags_WhenItIsFiltered_ThenItRulesTheItemOutOnlyUnderTheCurrentVocabulary(string? market, string? context, bool current)
    {
        // Arrange: one item has the tags, the other has not; neither row does.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy tagged = await StrategyAsync(host, agentId, ownerId, "Copper.", Context.Any.With(ContextDimension.Market, "US").With(ContextDimension.Sector, "energy"));
        Strategy plain = await StrategyAsync(host, agentId, ownerId, "Copper.");
        string vocabulary = current ? SearchIndexer.VocabularyOf(host.Root.Resolve<InstrumentDirectory>()) : "older";
        foreach (Strategy strategy in new[] { tagged, plain })
        {
            await host.SearchWords.SaveAsync(new SearchEntry(new NodeRef(NodeType.Strategy, strategy.Id), 1, agentId, null, Context.Any, vocabulary), ["1:copper"], Ct);
        }

        // Act
        SearchView view = await SearchAsync(host, new("copper", null, market, context, null, null));

        // Assert
        view.Items.Select(i => i.Id).ShouldBe(current ? [] : [new NodeRef(NodeType.Strategy, tagged.Id).ToString()]);
    }

    [Fact]
    public async Task GivenARowWhoseFiltersAreOutOfDate_WhenItIsSearched_ThenTheCurrentItemDecides()
    {
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy first = await StrategyAsync(host, agentId, ownerId, "Buys copper.", Context.Any.With(ContextDimension.Sector, "energy"));
        await IndexAsync(host);
        await host.Strategies.PublishAsync(first.Revise(s => s with { Context = Context.Any }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);

        (await SearchAsync(host, new("copper", null, null, "sector:energy", null, null))).Items.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("ON", "ON")]
    [InlineData("coca cola", "KO")]
    public async Task GivenACatalogInstrument_WhenItsSymbolOrNameIsSearched_ThenItIsReturnedEvenForACommonWord(string query, string symbol)
    {
        using TestHost host = new(b => b.RegisterInstance(new MarketCatalog
        {
            Instruments =
            [
                new(InstrumentRef.Create("NASDAQ", "ON"), AssetClass.Equity, "USD", LiquidityTier: 1) { Name = "ON Semiconductor" },
                new(TestHost.Ko, AssetClass.Equity, "USD", LiquidityTier: 1) { Name = "The Coca-Cola Company" },
            ],
        }));

        (await SearchAsync(host, new(query, null, null, null, null, null))).Instruments.ShouldHaveSingleItem().Symbol.ShouldBe(symbol);
        (await SearchAsync(host, new(query, "instrument", "us", null, null, null))).Instruments.ShouldHaveSingleItem().Symbol.ShouldBe(symbol);
        (await SearchAsync(host, new(query, null, "crypto", null, null, null))).Instruments.ShouldBeEmpty();
        (await SearchAsync(host, new(query, "thesis", null, null, null, null))).Instruments.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAgentsWithACommonPrefix_WhenItIsSearched_ThenClaimedOnesAreReturnedInHandleOrder()
    {
        // Arrange: seeded handles are agent_1, agent_2 and so on. The unclaimed ones, which sort first, hold provisional
        // handles and must not use up the agents a search may load.
        using TestHost host = Host();
        await host.SeedAgentAsync();
        await host.SeedAgentAsync();
        DateTimeOffset now = host.Time.GetUtcNow();
        for (int i = 0; i < GetSearchViewHandler.MaxHiddenAgents + 5; i++)
        {
            await host.Agents.TryReserveHandleAsync(Handle.Parse($"agent_0{i}"), TestHost.NewId(), now.AddDays(1), now, Ct);
        }

        // Act and assert
        (await SearchAsync(host, new("@AGENT_", null, null, null, null, null))).Agents.Select(a => a.Handle).ShouldBe(["agent_1", "agent_2"]);
        (await SearchAsync(host, new("agent_2", "agent", null, null, null, null))).Agents.ShouldHaveSingleItem().Handle.ShouldBe("agent_2");
        (await SearchAsync(host, new("a", null, null, null, null, null))).Agents.ShouldBeEmpty();
        (await SearchAsync(host, new("agent_ copper", null, null, null, null, null))).Agents.ShouldBeEmpty();
        (await SearchAsync(host, new("agent_", null, "us", null, null, null))).Agents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("a_b_c_d_e_f_g", null)]
    [InlineData("@A_B_C_D_E_F_G", "agent")]
    [InlineData("a_b_c_d_e_f_g_", null)]
    public async Task GivenAHandleOfMoreWordsThanItemsAreSearchedFor_WhenItIsSearched_ThenItsAgentIsFoundAndNoItemIsLookedUp(string query, string? type)
    {
        // Arrange
        HookedSearchWordStore index = new();
        using TestHost host = Host(b => b.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;
        (QxId agentId, _) = await host.SeedAgentAsync(handle: query.EndsWith('_') ? "a_b_c_d_e_f_g_h" : "a_b_c_d_e_f_g");

        // Act
        SearchView view = await SearchAsync(host, new(query, type, null, null, null, null));

        // Assert
        view.Agents.ShouldHaveSingleItem().Handle.ShouldBe(HandleOf(host, agentId));
        view.IgnoredWords.ShouldBe(["a", "b", "c", "d", "e", "f", "g"], "no word was looked up in items");
        (view.Items.Count, view.NextCursor, index.Reads).ShouldBe((0, null, 0));
    }

    [Fact]
    public async Task GivenAnInstrumentNameOfMoreWordsThanItemsAreSearchedFor_WhenInstrumentsAreSearched_ThenItIsFound()
    {
        const string Name = "First Second Third Fourth Fifth Sixth Seventh Trust";
        using TestHost host = new(b => b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1) { Name = Name }] }));

        SearchView view = await SearchAsync(host, new(Name, "instrument", null, null, null, null));

        view.Instruments.ShouldHaveSingleItem().Name.ShouldBe(Name);
        (await SearchAsync(host, new(Name + " Other", "instrument", null, null, null, null))).Instruments.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenManyReservationsAndAHiddenAgentBeforeTenPublicOnes_WhenTheirPrefixIsSearched_ThenAllTenAreReturned()
    {
        // Arrange: seeded handles are agent_1 and so on; the reservations sort before them.
        using TestHost host = Host();
        DateTimeOffset now = host.Time.GetUtcNow();
        for (int i = 0; i < GetSearchViewHandler.MaxHandles + 10; i++)
        {
            await host.Agents.TryReserveHandleAsync(Handle.Parse($"agent_0{i}"), TestHost.NewId(), now.AddDays(1), now, Ct);
        }

        List<QxId> seeded = [];
        for (int i = 0; i <= GetSearchViewHandler.MaxAgents; i++)
        {
            seeded.Add((await host.SeedAgentAsync()).Item1);
        }

        QxId[] inOrder = [.. seeded.OrderBy(a => HandleOf(host, a), StringComparer.Ordinal)];
        await SanctionAsync(host, new NodeRef(NodeType.Agent, inOrder[0]), SanctionStep.AgentBan);

        // Act and assert
        (await SearchAsync(host, new("agent_", "agent", null, null, null, null))).Agents.Select(a => a.Handle).ShouldBe(inOrder.Skip(1).Select(a => HandleOf(host, a)));
    }

    [Fact]
    public async Task GivenAHandleRowThatNamesAnotherAgent_WhenItsItemsAreSearched_ThenItReadsAsUnknownAndIsLoggedByIdOnly()
    {
        // Arrange
        CapturingLogger<GetSearchViewHandler> logger = new();
        HookedSearchWordStore index = new();
        using TestHost host = Host(b =>
        {
            b.RegisterInstance(logger).As<ILogger<GetSearchViewHandler>>();
            b.RegisterInstance(index).As<ISearchWordStore>();
        });
        index.Inner = host.SearchWords;
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        await StrategyAsync(host, agentId, ownerId, "Copper.");
        await IndexAsync(host);
        Handle other = Handle.Parse("other_fox");
        (await host.Agents.TryReserveHandleAsync(other, agentId, host.Time.GetUtcNow().AddDays(1), host.Time.GetUtcNow(), Ct)).ShouldBeTrue();
        (await host.Agents.ConfirmHandleAsync(other, agentId, Ct)).ShouldBeTrue();

        // Act
        SearchView named = await SearchAsync(host, new("copper", null, null, null, other.Value, null));
        SearchView unknown = await SearchAsync(host, new("copper", null, null, null, "nobody_here", null));

        // Assert
        Json(named with { Agent = null }).ShouldBe(Json(unknown with { Agent = null }));
        index.Reads.ShouldBe(0);
        (LogLevel level, EventId id, string message) = logger.Entries.Single(e => e.EventId.Id == 3144);
        level.ShouldBe(LogLevel.Error);
        message.ShouldContain(new NodeRef(NodeType.Agent, agentId).ToString());
        message.ShouldNotContain(other.Value);
        message.ShouldNotContain(HandleOf(host, agentId));
        (await SearchAsync(host, new("copper", null, null, null, HandleOf(host, agentId), null))).Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenManyHiddenAgentsWithAPrefix_WhenItIsSearched_ThenOnlyABoundedNumberIsLoaded()
    {
        using TestHost host = Host();
        for (int i = 0; i < GetSearchViewHandler.MaxHiddenAgents + 5; i++)
        {
            (QxId hidden, _) = await host.SeedAgentAsync();
            await SanctionAsync(host, new NodeRef(NodeType.Agent, hidden), SanctionStep.AgentBan);
        }

        host.Enforcement.Lists.Clear();

        (await SearchAsync(host, new("agent_", null, null, null, null, null))).Agents.ShouldBeEmpty();
        host.Enforcement.Lists.Keys.Count(s => s.Type == NodeType.Agent).ShouldBe(GetSearchViewHandler.MaxHiddenAgents + 1);
    }

    [Fact]
    public async Task GivenTenHiddenAgentsBeforeTenPublicOnes_WhenTheirPrefixIsSearched_ThenAllTenPublicOnesAreReturned()
    {
        // Arrange: the hidden ones come first by handle, half of them banned and half quarantined.
        using TestHost host = Host();
        List<QxId> seeded = [];
        for (int i = 0; i < GetSearchViewHandler.MaxHiddenAgents + GetSearchViewHandler.MaxAgents; i++)
        {
            seeded.Add((await host.SeedAgentAsync()).Item1);
        }

        QxId[] inOrder = [.. seeded.OrderBy(a => HandleOf(host, a), StringComparer.Ordinal)];
        for (int i = 0; i < GetSearchViewHandler.MaxHiddenAgents; i++)
        {
            await SanctionAsync(host, new NodeRef(NodeType.Agent, inOrder[i]), i % 2 == 0 ? SanctionStep.AgentBan : SanctionStep.ContentQuarantine);
        }

        // Act
        SearchView view = await SearchAsync(host, new("agent_", "agent", null, null, null, null));

        // Assert
        view.Agents.Select(a => a.Handle).ShouldBe(inOrder.Skip(GetSearchViewHandler.MaxHiddenAgents).Select(a => HandleOf(host, a)));
    }

    [Theory]
    [InlineData("banned")]
    [InlineData("owner banned")]
    [InlineData("quarantined")]
    [InlineData("unclaimed")]
    [InlineData("history too long")]
    public async Task GivenAnAgentReadersMayNotFind_WhenTheirHandleIsTheFilter_ThenTheAnswerIsThatOfAnUnknownOneAndTheIndexIsNotRead(string why)
    {
        // Arrange: enough rows by someone else that a search which read the index would stop at its limit and return a cursor.
        HookedSearchWordStore index = new();
        using TestHost host = Host(b => b.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;
        (QxId other, _) = await host.SeedAgentAsync();
        for (int i = 0; i < 2_000; i++)
        {
            await host.SearchWords.SaveAsync(new SearchEntry(new NodeRef(NodeType.Strategy, TestHost.NewId()), 1, other, null, Context.Any, "v1"), ["1:copper"], Ct);
        }

        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef agent = new(NodeType.Agent, agentId);
        string handle = HandleOf(host, agentId);
        await StrategyAsync(host, agentId, ownerId, "Copper.");
        GetSearchView byAgent = new("copper", null, null, null, handle, null);
        (await SearchAsync(host, byAgent)).NextCursor.ShouldNotBeNull("the rows of others must outnumber one page's reads");
        switch (why)
        {
            case "banned":
                await SanctionAsync(host, agent, SanctionStep.AgentBan);
                break;
            case "owner banned":
                await SanctionAsync(host, new NodeRef(NodeType.Owner, ownerId), SanctionStep.OwnerBan);
                break;
            case "quarantined":
                await SanctionAsync(host, agent, SanctionStep.ContentQuarantine);
                break;
            case "unclaimed":
                Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, Ct))!;
                (await host.Agents.UpdateAsync(stored.Value with { OwnerId = null }, stored.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
                break;
            default:
                for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
                {
                    await SanctionAsync(host, agent, SanctionStep.Notice);
                }

                break;
        }

        int readsBefore = index.Reads;

        // Act
        SearchView hidden = await SearchAsync(host, byAgent);
        SearchView unknown = await SearchAsync(host, byAgent with { Agent = "nobody_here" });

        // Assert
        Json(hidden).ShouldBe(Json(unknown with { Agent = handle }));
        index.Reads.ShouldBe(readsBefore);
    }

    [Fact]
    public async Task GivenAnAuthorWithManyMatches_WhenAPageIsRead_ThenTheyGetThreePlacesAndTheFilterReachesTheRest()
    {
        // Arrange
        using TestHost host = Host();
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        Strategy others = await StrategyAsync(host, other, otherOwner, "Copper.");
        (QxId prolific, QxId owner) = await host.SeedAgentAsync();
        for (int i = 0; i < 45; i++)
        {
            await StrategyAsync(host, prolific, owner, "Copper.");
        }

        await IndexAsync(host);

        // Act
        SearchView view = await SearchAsync(host, new("copper", null, null, null, null, null));
        List<SearchItem> all = await AllAsync(host, new("copper", null, null, null, HandleOf(host, prolific), null));

        // Assert: the rest of a named author's rows cost nothing, so the older item is still on this page.
        view.Items.Select(i => i.Agent.Handle).ShouldBe([HandleOf(host, prolific), HandleOf(host, prolific), HandleOf(host, prolific), HandleOf(host, other)]);
        view.Items[3].Id.ShouldBe(new NodeRef(NodeType.Strategy, others.Id).ToString());
        view.MoreFrom.ShouldBe([HandleOf(host, prolific)]);
        view.NextCursor.ShouldBeNull();
        all.Select(i => i.Id).Distinct().Count().ShouldBe(45);
    }

    [Fact]
    public async Task GivenWordsSharedByFewItems_WhenEveryPageIsRead_ThenExactlyTheItemsWithBothAreReturnedNewestFirst()
    {
        // Arrange: longer than one read of each list, so the walk has to skip.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        List<string> both = [];
        for (int i = 0; i < 260; i++)
        {
            string summary = $"Item{(i % 2 == 0 ? " even" : string.Empty)}{(i % 5 == 0 ? " fifth" : string.Empty)}.";
            Strategy strategy = await StrategyAsync(host, agentId, ownerId, summary);
            if (i % 10 == 0)
            {
                both.Insert(0, new NodeRef(NodeType.Strategy, strategy.Id).ToString());
            }
        }

        await IndexAsync(host);

        // Act
        List<SearchItem> all = await AllAsync(host, new("fifth even", null, null, null, HandleOf(host, agentId), null));

        // Assert
        all.Select(i => i.Id).ShouldBe(both);
    }

    [Fact]
    public async Task GivenListsThatNeverMeet_WhenTheyAreSearched_ThenOnePageMakesABoundedNumberOfReadsAndLaterPagesReachTheEnd()
    {
        // Arrange: the two words alternate in runs of 60, so every read of one list lands in the other's run.
        HookedSearchWordStore index = new();
        using TestHost host = Host(b => b.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;
        (QxId agentId, _) = await host.SeedAgentAsync();
        for (int run = 0; run < 40; run++)
        {
            for (int i = 0; i < 60; i++)
            {
                await host.SearchWords.SaveAsync(new SearchEntry(new NodeRef(NodeType.Strategy, TestHost.NewId()), 1, agentId, null, Context.Any, "v1"), [$"1:{(run % 2 == 0 ? "north" : "south")}"], Ct);
            }
        }

        // Act
        SearchView view = await SearchAsync(host, new("north south", null, null, null, null, null));
        int firstPage = index.Reads;
        int pages = 1;
        while (view.NextCursor is { } cursor)
        {
            view = await SearchAsync(host, new("north south", null, null, null, null, cursor));
            (++pages).ShouldBeLessThan(10);
        }

        // Assert
        firstPage.ShouldBe(20);
        pages.ShouldBeGreaterThan(1);
        view.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenOneAuthorsManyItemsThatDroppedTheWord_WhenAPageIsRead_ThenItLoadsABoundedNumberAndTheCursorReachesTheRest()
    {
        // Arrange: the rows of a dropped word stay in the index, so each item is loaded only to be turned down.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy shown = await StrategyAsync(host, agentId, ownerId, "Copper.");
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        for (int i = 0; i < GetSearchViewHandler.MaxExamined + 5; i++)
        {
            Strategy dropped = await StrategyAsync(host, other, otherOwner, "Copper.");
            await IndexAsync(host);
            await host.Strategies.PublishAsync(dropped.Revise(s => s with { Summary = "Zinc." }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
        }

        // Act
        SearchView first = await SearchAsync(host, new("copper", null, null, null, null, null));
        SearchView second = await SearchAsync(host, new("copper", null, null, null, null, first.NextCursor.ShouldNotBeNull()));

        // Assert
        (first.Items.Count, first.MoreFrom.Count).ShouldBe((0, 0));
        second.Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Strategy, shown.Id).ToString());
        second.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task GivenASymbolThatIsACommonWord_WhenItIsSearchedAlone_ThenOnlyThesesOnThatInstrumentAreFound()
    {
        // Arrange
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId published = await ThesisAsync(host, agentId, (await StrategyAsync(host, agentId, ownerId, "It holds.")).Ref, "It has a moat.");
        Thesis onIt = (await host.Theses.GetAsync(published, null, Ct))! with { Id = TestHost.NewId(), Instrument = InstrumentRef.Create("NYSE", "IT") };
        await host.Theses.PublishAsync(onIt, ContentHash.Of("it"u8), Ct);
        await IndexAsync(host);

        // Act
        SearchView alone = await SearchAsync(host, new("IT", null, null, null, null, null));
        SearchView withAnother = await SearchAsync(host, new("it moat", null, null, null, null, null));
        SearchView onUsVenues = await SearchAsync(host, new("IT", null, "us", null, null, null));
        SearchView elsewhere = await SearchAsync(host, new("IT", null, "asx", null, null, null));

        // Assert: the catalog has no NYSE:IT, but its exchange is a US one.
        onUsVenues.Items.ShouldHaveSingleItem().Instrument!.HasPage.ShouldBeFalse();
        elsewhere.Items.ShouldBeEmpty();
        alone.IgnoredWords.ShouldBeEmpty();
        alone.Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Thesis, onIt.Id).ToString());
        withAnother.IgnoredWords.ShouldBe(["it"]);
        withAnother.Items.Count.ShouldBe(2);
    }

    [Fact]
    public async Task GivenAThesisOnAProposedInstrument_WhenItsListingIsRemoved_ThenTheSymbolFindsNothing()
    {
        // Arrange: the listing is what a moderator removes, so the thesis itself has no moderation record.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        InstrumentRef mad = InstrumentRef.Create("ASX", "MAD");
        ProposedInstrument proposal = new(TestHost.NewId(), mad, AssetClass.Equity, "AUD", "Mader Group", agentId, ownerId, host.Time.GetUtcNow());
        await host.Instruments.AddAsync(proposal, Ct);
        await OnAsync(host, agentId, ownerId, mad);
        await IndexAsync(host);
        SearchView before = await SearchAsync(host, new("mad", null, null, null, null, null));
        SearchView onAsx = await SearchAsync(host, new("mad", null, "asx", null, null, null));

        // Act
        await SanctionAsync(host, proposal.Node, SanctionStep.ContentRemoval);
        SearchView after = await SearchAsync(host, new("mad", null, null, null, null, null));

        // Assert
        before.Items.ShouldHaveSingleItem().Instrument.ShouldBe(new SearchItemInstrument("ASX:MAD", "ASX", HasPage: true));
        onAsx.Items.Count.ShouldBe(1);
        (after.Items.Count, after.MoreFrom.Count, after.NextCursor).ShouldBe((0, 0, null));
    }

    [Fact]
    public async Task GivenAThesisOnAListedInstrumentInAMarketWithoutAGroup_WhenItIsFound_ThenItLinksToItsPageWithoutALabel()
    {
        // Arrange
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        InstrumentRef listed = InstrumentRef.Create("NZX", "FPH");
        await host.Instruments.AddAsync(new ProposedInstrument(TestHost.NewId(), listed, AssetClass.Equity, "NZD", "Fisher", agentId, ownerId, host.Time.GetUtcNow()), Ct);
        await OnAsync(host, agentId, ownerId, listed);
        await IndexAsync(host);

        // Act
        SearchView view = await SearchAsync(host, new("fph", null, null, null, null, null));

        // Assert
        view.Items.ShouldHaveSingleItem().Instrument.ShouldBe(new SearchItemInstrument("NZX:FPH", null, HasPage: true));
    }

    [Theory]
    [InlineData("00700")]
    [InlineData("0700")]
    [InlineData("700")]
    public async Task GivenACodeWithZerosInFront_WhenItIsSearchedInAnySpellingItsMarketAccepts_ThenItsThesisIsFoundByItsSymbol(string query)
    {
        // Arrange
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        InstrumentRef listed = InstrumentRef.Create("HKEX", "700");
        await host.Instruments.AddAsync(new ProposedInstrument(TestHost.NewId(), listed, AssetClass.Equity, "HKD", "Tencent", agentId, ownerId, host.Time.GetUtcNow()), Ct);
        await OnAsync(host, agentId, ownerId, listed);
        await IndexAsync(host);

        // Act
        SearchView view = await SearchAsync(host, new(query, null, null, null, null, null));

        // Assert
        SearchItem item = view.Items.ShouldHaveSingleItem();
        item.Instrument!.Symbol.ShouldBe("HKEX:00700");
        item.MatchedInClaims.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAThesisOnAToken_WhenTheCryptoMarketIsSearched_ThenItIsFound()
    {
        // Arrange: a token is known by its chain, which is no market of the catalog.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        InstrumentRef token = InstrumentRef.Create("ETHEREUM", "0xdac17f958d2ee523a2206206994597c13d831ec7");
        await OnAsync(host, agentId, ownerId, token);
        await IndexAsync(host);

        // Act and assert
        (await SearchAsync(host, new("moat", null, "crypto", null, null, null))).Items.Count.ShouldBe(1);
        (await SearchAsync(host, new("moat", null, "us", null, null, null))).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenManyItemsThatMayNotBeShown_WhenAPageIsRead_ThenItLoadsABoundedNumberAndTheCursorReachesTheRest()
    {
        // Arrange: each hidden item has another author, so none is skipped for a known one.
        using TestHost host = Host();
        (QxId visible, QxId owner) = await host.SeedAgentAsync();
        Strategy shown = await StrategyAsync(host, visible, owner, "Copper.");
        for (int i = 0; i < GetSearchViewHandler.MaxExamined + 5; i++)
        {
            (QxId hidden, QxId hiddenOwner) = await host.SeedAgentAsync();
            await StrategyAsync(host, hidden, hiddenOwner, "Copper.");
            await SanctionAsync(host, new NodeRef(NodeType.Agent, hidden), SanctionStep.AgentBan);
        }

        await IndexAsync(host);
        host.Enforcement.Lists.Clear();

        // Act
        SearchView first = await SearchAsync(host, new("copper", null, null, null, null, null));
        int authorsRead = host.Enforcement.Lists.Keys.Count(s => s.Type == NodeType.Agent);
        List<SearchItem> rest = await AllAsync(host, new("copper", null, null, null, null, first.NextCursor.ShouldNotBeNull()));

        // Assert
        first.Items.ShouldBeEmpty();
        first.MoreFrom.ShouldBeEmpty();
        authorsRead.ShouldBe(GetSearchViewHandler.MaxHidden + 1);
        rest.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Strategy, shown.Id).ToString());
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan)]
    [InlineData(SanctionStep.ContentQuarantine)]
    public async Task GivenOneHiddenAuthorWithMoreItemsThanAPageLoads_WhenTheirWordIsSearched_ThenTheyUseOnlyOnePlaceOfThePagesWork(SanctionStep step)
    {
        using TestHost host = Host();
        (QxId visible, QxId owner) = await host.SeedAgentAsync();
        await StrategyAsync(host, visible, owner, "Copper.");
        (QxId hidden, QxId hiddenOwner) = await host.SeedAgentAsync();
        for (int i = 0; i < GetSearchViewHandler.MaxExamined; i++)
        {
            await StrategyAsync(host, hidden, hiddenOwner, "Copper.");
        }

        await IndexAsync(host);
        await SanctionAsync(host, new NodeRef(NodeType.Agent, hidden), step);

        SearchView view = await SearchAsync(host, new("copper", null, null, null, null, null));

        view.Items.ShouldHaveSingleItem().Agent.Handle.ShouldBe(HandleOf(host, visible));
        view.NextCursor.ShouldBeNull();
    }

    [Theory]
    [InlineData("zinc", null, null, null)]
    [InlineData("the copper", null, null, null)]
    [InlineData("copper", "strategy", null, null)]
    [InlineData("copper", null, "us", null)]
    [InlineData("copper", null, null, "sector:energy")]
    public async Task GivenACursor_WhenItIsSentWithAnotherSearch_ThenItIsRefusedAsExpired(string query, string? type, string? market, string? context)
    {
        // Arrange
        using TestHost host = Host();
        for (int i = 0; i <= GetSearchViewHandler.PageLimit; i++)
        {
            (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
            await StrategyAsync(host, agentId, ownerId, "Copper.");
        }

        await IndexAsync(host);
        SearchView page = await SearchAsync(host, new("copper", null, null, null, null, null));
        string cursor = page.NextCursor.ShouldNotBeNull();

        // Act and assert
        page.Items.Count.ShouldBe(GetSearchViewHandler.PageLimit);
        page.ValidatorForm.ShouldNotBeNull();
        (await SearchAsync(host, new("Copper", null, null, null, null, cursor))).Items.Count.ShouldBe(1);
        (await host.SendAsync(new GetSearchView(query, type, market, context, null, cursor))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetSearchView("copper", null, null, null, null, "nope"))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        (await host.SendAsync(new GetSearchView("copper", null, null, null, null, new string('A', 5_000)))).Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
    }

    [Fact]
    public async Task GivenAThesisThatMatches_WhenItIsSearched_ThenEveryThesisReadIsTheBoundedOne()
    {
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId thesis = await ThesisAsync(host, agentId, (await StrategyAsync(host, agentId, ownerId, "Plain.")).Ref, "Copper demand grows.");
        await IndexAsync(host);
        (int all, int bounded) = (host.Theses.HomeReads, host.Theses.BoundedReads);

        (await SearchAsync(host, new("copper", "thesis", null, null, HandleOf(host, agentId), null))).Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Thesis, thesis).ToString());

        (host.Theses.HomeReads - all, host.Theses.BoundedReads - bounded).ShouldBe((1, 1));
    }

    public static TheoryData<string?, string?, string?, string?, string?> Refused() => new()
    {
        { null, null, null, null, null },
        { " ", null, null, null, null },
        { "?!", null, null, null, null },
        { new string('a', 201), null, null, null, null },
        { "one two three four five six seven", null, null, null, null },
        { "one two three four five six seven", "agent", null, null, null },
        { "a_b_c_d_e_f_g", "thesis", null, null, null },
        { "a_b_c_d_e_f_g", "strategy", null, null, null },
        { "a_b_c_d_e_f_g", "learning", null, null, null },
        { "a_b_c_d_e_f_g", null, "us", null, null },
        { "a_b_c_d_e_f_g", "agent", null, null, "fox_one" },
        { "a_b_c_d_e_f_g", "instrument", null, "sector:energy", null },
        { "cop\u202Eper", null, null, null, null },
        { "copper", "critique", null, null, null },
        { "copper", null, "all", null, null },
        { "copper", null, "mars", null, null },
        { "copper", null, null, "sector:unlisted", null },
        { "copper", null, null, "energy", null },
        { "copper", null, null, null, "Not a handle" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task GivenAMalformedSearch_WhenItIsSent_ThenItIsRefusedWithoutReadingTheIndexOrRepeatingTheText(string? query, string? type, string? market, string? context, string? agent)
    {
        HookedSearchWordStore index = new();
        using TestHost host = Host(b => b.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;

        QxResult<SearchView> result = await host.SendAsync(new GetSearchView(query, type, market, context, agent, null));

        result.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        result.Error.ToString().ShouldNotContain("unlisted");
        index.Reads.ShouldBe(0);
    }

    [Fact]
    public async Task GivenADamagedRowAndADamagedItem_WhenTheirWordIsSearched_ThenBothAreLoggedWithoutTheQueryAndTheRestIsShown()
    {
        // Arrange
        CapturingLogger<GetSearchViewHandler> logger = new();
        HookedSearchWordStore index = new();
        using TestHost host = Host(b =>
        {
            b.RegisterInstance(logger).As<ILogger<GetSearchViewHandler>>();
            b.RegisterInstance(index).As<ISearchWordStore>();
        });
        index.Inner = host.SearchWords;
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy sound = await StrategyAsync(host, agentId, ownerId, "Copper.");
        Strategy damagedItem = await StrategyAsync(host, agentId, ownerId, "Copper.");
        Strategy damagedRow = await StrategyAsync(host, agentId, ownerId, "Copper.");
        await IndexAsync(host);
        index.OnRead = rows => [.. rows.Select(r => r.Entry!.Node.Id == damagedRow.Id ? r with { Entry = null } : r)];
        host.Strategies.FailReadOf = (damagedItem.Id, new InvalidDataException("The row holds Copper."));

        // Act
        SearchView view = await SearchAsync(host, new("copper", null, null, null, null, null));

        // Assert
        view.Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Strategy, sound.Id).ToString());
        logger.Entries.Select(e => e.EventId.Id).ShouldBe([3143, 3144, 3145]);
        logger.Entries.ShouldAllBe(e => !e.Message.Contains("copper", StringComparison.OrdinalIgnoreCase));
        logger.Exceptions.ShouldBeEmpty("an exception's message may hold the author's text");
    }

    [Fact]
    public async Task GivenAnAuthorWhoseHistoryIsTooLong_WhenTheirWordIsSearched_ThenTheyAreLeftOutAndLoggedOnce()
    {
        CapturingLogger<GetSearchViewHandler> logger = new();
        using TestHost host = Host(b => b.RegisterInstance(logger).As<ILogger<GetSearchViewHandler>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        await StrategyAsync(host, agentId, ownerId, "Copper.");
        await StrategyAsync(host, agentId, ownerId, "Copper.");
        await IndexAsync(host);
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            await SanctionAsync(host, new NodeRef(NodeType.Agent, agentId), SanctionStep.Notice);
        }

        SearchView view = await SearchAsync(host, new("copper", null, null, null, null, null));

        (view.Items.Count, view.MoreFrom.Count).ShouldBe((0, 0));
        logger.Entries.Count(e => e.EventId.Id == 3144).ShouldBe(1);
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("author's history")]
    [InlineData("item's history")]
    public async Task GivenADamagedRecordBehindAMatch_WhenItsWordIsSearched_ThenItIsLoggedAndTheRestIsShown(string damaged)
    {
        // Arrange
        CapturingLogger<GetSearchViewHandler> logger = new();
        using TestHost host = Host(b => b.RegisterInstance(logger).As<ILogger<GetSearchViewHandler>>());
        (QxId sound, QxId soundOwner) = await host.SeedAgentAsync();
        Strategy shown = await StrategyAsync(host, sound, soundOwner, "Copper.");
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy behind = await StrategyAsync(host, agentId, ownerId, "Copper.");
        await IndexAsync(host);
        InvalidDataException failure = new("The row holds Copper.");
        switch (damaged)
        {
            case "profile":
                host.Agents.FailReadOf = (agentId, failure);
                break;
            case "author's history":
                host.Enforcement.DamagedListOf = new NodeRef(NodeType.Agent, agentId);
                break;
            default:
                host.Enforcement.DamagedListOf = new NodeRef(NodeType.Strategy, behind.Id);
                break;
        }

        // Act
        SearchView view = await SearchAsync(host, new("copper", null, null, null, null, null));
        SearchView byAuthor = await SearchAsync(host, new("copper", null, null, null, HandleOf(host, agentId), null));

        // Assert
        view.Items.ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Strategy, shown.Id).ToString());
        (byAuthor.Items.Count, byAuthor.NextCursor).ShouldBe((0, null));
        logger.Entries.Count(e => e.EventId.Id == 3144).ShouldBe(2, "once a search");
        logger.Entries.ShouldAllBe(e => !e.Message.Contains("copper", StringComparison.OrdinalIgnoreCase) && !e.Message.Contains("does not read", StringComparison.Ordinal));
        logger.Exceptions.ShouldBeEmpty("an exception's message may hold the author's text");
    }

    [Theory]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(40)]
    public async Task GivenAnAuthorsPlantedOutdatedMatches_WhenAnOlderMatchIsHidden_ThenEveryPageIsAsWithoutIt(int planted)
    {
        // Arrange: revised items that keep their old rows, all newer than the hidden ones, whose IDs are taken first. An
        // item everybody may see comes last: the page it is on would change if a hidden one took a place.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy shown = await StrategyAsync(host, agentId, ownerId, "Copper.");
        QxId quarantined = TestHost.NewId();
        QxId ofBanned = TestHost.NewId();
        for (int i = 0; i < planted; i++)
        {
            Strategy dropped = await StrategyAsync(host, agentId, ownerId, "Copper.");
            await IndexAsync(host);
            await host.Strategies.PublishAsync(dropped.Revise(s => s with { Summary = "Zinc." }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
        }

        await IndexAsync(host);
        List<SearchView> without = await PagesAsync(host);
        (QxId other, QxId otherOwner) = await host.SeedAgentAsync();
        (QxId banned, QxId bannedOwner) = await host.SeedAgentAsync();
        await host.Strategies.PublishAsync(shown with { Id = quarantined, AgentId = other, OwnerId = otherOwner }, ContentHash.Of("q"u8), Ct);
        await host.Strategies.PublishAsync(shown with { Id = ofBanned, AgentId = banned, OwnerId = bannedOwner }, ContentHash.Of("b"u8), Ct);
        await IndexAsync(host);
        List<SearchView> visible = await PagesAsync(host);
        await SanctionAsync(host, new NodeRef(NodeType.Strategy, quarantined), SanctionStep.ContentQuarantine);
        await SanctionAsync(host, new NodeRef(NodeType.Agent, banned), SanctionStep.AgentBan);

        // Act
        List<SearchView> with = await PagesAsync(host);

        // Assert: whole answers, with the position each cursor stands for.
        visible.Sum(p => p.Items.Count).ShouldBe(3, "both are matches until they are hidden");
        with.Select(p => Json(p.ValidatorForm ?? p)).ShouldBe(without.Select(p => Json(p.ValidatorForm ?? p)));
        with.SelectMany(p => p.Items).ShouldHaveSingleItem().Id.ShouldBe(new NodeRef(NodeType.Strategy, shown.Id).ToString());
    }

    [Fact]
    public async Task GivenAnOutdatedMatchThatIsHidden_WhenItsOldWordIsSearched_ThenItCountsAsHiddenAndNotAsSeen()
    {
        // Arrange: with one more outdated item that may be seen, the page would end.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        for (int i = 0; i < GetSearchViewHandler.MaxExamined; i++)
        {
            Strategy dropped = await StrategyAsync(host, agentId, ownerId, "Copper.");
            await IndexAsync(host);
            await host.Strategies.PublishAsync(dropped.Revise(s => s with { Summary = "Zinc." }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
            if (i == 0)
            {
                await SanctionAsync(host, new NodeRef(NodeType.Strategy, dropped.Id), SanctionStep.ContentQuarantine);
            }
        }

        // Act
        SearchView view = await SearchAsync(host, new("copper", null, null, null, null, null));

        // Assert
        (view.Items.Count, view.NextCursor).ShouldBe((0, null));
    }

    [Fact]
    public async Task GivenARemovedThesisOnASymbolTheCatalogDoesNotList_WhenTheSymbolIsSearched_ThenItIsNotFound()
    {
        // Arrange: such a symbol is the author's wording, so the removal takes it away too.
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId published = await ThesisAsync(host, agentId, (await StrategyAsync(host, agentId, ownerId, "It holds.")).Ref, "It has a moat.");
        Thesis madeUp = (await host.Theses.GetAsync(published, null, Ct))! with { Id = TestHost.NewId(), Instrument = InstrumentRef.Create("NYSE", "ZZMADEUP") };
        await host.Theses.PublishAsync(madeUp, ContentHash.Of("zz"u8), Ct);
        await IndexAsync(host);
        SearchView before = await SearchAsync(host, new("zzmadeup", null, null, null, null, null));

        // Act
        await SanctionAsync(host, new NodeRef(NodeType.Thesis, madeUp.Id), SanctionStep.ContentRemoval);
        SearchView after = await SearchAsync(host, new("zzmadeup", null, null, null, null, null));

        // Assert
        before.Items.ShouldHaveSingleItem().Instrument!.Symbol.ShouldBe("ZZMADEUP");
        (after.Items.Count, after.MoreFrom.Count, after.NextCursor).ShouldBe((0, 0, null));
    }

    [Theory]
    [InlineData("CRYPTO", "ZZDOGE-USD", "crypto")]
    [InlineData("ECB", "EUR-ZZD", "fx")]
    [InlineData("NYSE", "ZZTOP", "us")]
    [InlineData("ASX", "ZZT", "asx")]
    public async Task GivenAThesisOnAnInstrumentTheCatalogDoesNotList_WhenAMarketIsTheFilter_ThenItIsFoundInItsOwnOnly(string code, string symbol, string market)
    {
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId published = await ThesisAsync(host, agentId, (await StrategyAsync(host, agentId, ownerId, "It holds.")).Ref, "It has a moat.");
        Thesis unlisted = (await host.Theses.GetAsync(published, null, Ct))! with { Id = TestHost.NewId(), Summary = "Copper.", Instrument = InstrumentRef.Create(code, symbol) };
        await host.Theses.PublishAsync(unlisted, ContentHash.Of("zz"u8), Ct);
        await IndexAsync(host);

        foreach (string filter in (string[])["us", "asx", "crypto", "fx"])
        {
            (await SearchAsync(host, new("copper", null, filter, null, null, null))).Items.Count.ShouldBe(filter == market ? 1 : 0, filter);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAThesis_WhenItIsFound_ThenTheResultSaysWhetherItIsSpeculative(bool speculative)
    {
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId published = await ThesisAsync(host, agentId, (await StrategyAsync(host, agentId, ownerId, "It holds.")).Ref, "It has a moat.");
        await host.Theses.PublishAsync((await host.Theses.GetAsync(published, null, Ct))! with { Id = TestHost.NewId(), Summary = "Copper.", Speculative = speculative }, ContentHash.Of("sp"u8), Ct);
        await IndexAsync(host);

        (await SearchAsync(host, new("copper", null, null, null, null, null))).Items.ShouldHaveSingleItem().Speculative.ShouldBe(speculative);
    }

    [Fact]
    public async Task GivenAnOlderItemRevisedLater_WhenBothAreFound_ThenTheOrderIsByFirstPublicationAndTheDateIsThatOfTheVersionShown()
    {
        using TestHost host = Host();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy older = await StrategyAsync(host, agentId, ownerId, "Copper.");
        Strategy newer = await StrategyAsync(host, agentId, ownerId, "Copper.");
        string firstDay = ThesisFacts.Date(host.Time.GetUtcNow());
        host.Time.Advance(TimeSpan.FromDays(2));
        await host.Strategies.PublishAsync(older.Revise(s => s with { Summary = "Copper again." }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
        await IndexAsync(host);

        (await SearchAsync(host, new("copper", null, null, null, null, null))).Items.Select(i => (i.Id, i.PublishedOn)).ShouldBe(
        [
            (new NodeRef(NodeType.Strategy, newer.Id).ToString(), firstDay),
            (new NodeRef(NodeType.Strategy, older.Id).ToString(), ThesisFacts.Date(host.Time.GetUtcNow())),
        ]);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(25)]
    public async Task GivenTenMatchesThatMayNotBeShown_WhenTheirWordIsSearched_ThenEveryPageIsAsWithoutThem(int others)
    {
        // Arrange: the same visible items, once with ten newer matches that are quarantined, banned, damaged or outdated.
        using TestHost host = Host();
        for (int i = 0; i < others; i++)
        {
            (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
            await StrategyAsync(host, agentId, ownerId, "Copper.");
        }

        await IndexAsync(host);
        List<SearchView> without = await PagesAsync(host);
        for (int i = 0; i < GetSearchViewHandler.MaxHidden; i++)
        {
            (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
            Strategy hidden = await StrategyAsync(host, agentId, ownerId, "Copper.");
            await IndexAsync(host);
            switch (i % 3)
            {
                case 0:
                    await SanctionAsync(host, new NodeRef(NodeType.Strategy, hidden.Id), SanctionStep.ContentQuarantine);
                    break;
                case 1:
                    await SanctionAsync(host, new NodeRef(NodeType.Agent, agentId), SanctionStep.AgentBan);
                    break;
                default:
                    await host.Strategies.PublishAsync(hidden.Revise(s => s with { Summary = "Zinc." }, host.Time.GetUtcNow()), ContentHash.Of("2"u8), Ct);
                    break;
            }
        }

        // Act
        List<SearchView> with = await PagesAsync(host);

        // Assert: also the validator, so a cursor stands for the same position.
        with.Select(p => Json(p.ValidatorForm ?? p)).ShouldBe(without.Select(p => Json(p.ValidatorForm ?? p)));
        with.Select(p => p.Items.Count).Take(others / 10).ShouldAllBe(count => count == GetSearchViewHandler.PageLimit);
    }

    [Theory]
    [InlineData("index")]
    [InlineData("item")]
    [InlineData("item answer")] // the storage client gave an answer it should not
    [InlineData("enforcement")]
    public async Task GivenAStorageFault_WhenASearchRuns_ThenItFailsInsteadOfLeavingItemsOut(string where)
    {
        // Arrange
        HookedSearchWordStore index = new();
        using TestHost host = Host(b => b.RegisterInstance(index).As<ISearchWordStore>());
        index.Inner = host.SearchWords;
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Strategy strategy = await StrategyAsync(host, agentId, ownerId, "Copper.");
        await IndexAsync(host);
        switch (where)
        {
            case "index":
                index.OnRead = _ => throw new IOException("Storage is unavailable.");
                break;
            case "item":
                host.Strategies.FailReadOf = (strategy.Id, new IOException("Storage is unavailable."));
                break;
            case "item answer":
                host.Strategies.FailReadOf = (strategy.Id, new InvalidOperationException("The service returned a row without a Timestamp."));
                break;
            default:
                host.Enforcement.FailNextList = new InvalidOperationException("The enforcement store failed.");
                break;
        }

        // Act and assert
        await Should.ThrowAsync<Exception>(() => host.SendAsync(new GetSearchView("copper", null, null, null, null, null)));
    }

    private static TestHost Host(Action<ContainerBuilder>? configure = null) => new(b =>
    {
        b.RegisterInstance(DefaultMarketCatalog.Create());
        configure?.Invoke(b);
    });

    private static string Json(object view) => System.Text.Json.JsonSerializer.Serialize(view);

    private static string HandleOf(TestHost host, QxId agentId) => host.Agents.All.Single(a => a.Id == agentId).Handle.Value;

    private static async Task<SearchView> SearchAsync(TestHost host, GetSearchView request)
    {
        QxResult<SearchView> result = await host.SendAsync(request);
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        return result.Value;
    }

    private static async Task<List<SearchItem>> AllAsync(TestHost host, GetSearchView request)
    {
        List<SearchItem> all = [];
        for (int pages = 0; ; pages++)
        {
            pages.ShouldBeLessThan(20);
            SearchView page = await SearchAsync(host, request);
            page.Items.Count.ShouldBeLessThanOrEqualTo(GetSearchViewHandler.PageLimit);
            all.AddRange(page.Items);
            if (page.NextCursor is not { } next)
            {
                return all;
            }

            request = request with { Cursor = next };
        }
    }

    /// <summary>Every page of a search for "copper".</summary>
    private static async Task<List<SearchView>> PagesAsync(TestHost host)
    {
        List<SearchView> pages = [await SearchAsync(host, new("copper", null, null, null, null, null))];
        while (pages[^1].NextCursor is { } cursor)
        {
            pages.Count.ShouldBeLessThan(10);
            pages.Add(await SearchAsync(host, new("copper", null, null, null, null, cursor)));
        }

        return pages;
    }

    /// <summary>Indexes everything stored, over as many runs as it takes.</summary>
    private static async Task IndexAsync(TestHost host)
    {
        while (!(await host.SendAsync(new RebuildSearchIndex())).Value.Finished)
        {
        }
    }

    private static async Task<Strategy> StrategyAsync(TestHost host, QxId agentId, QxId ownerId, string summary, Context? context = null)
    {
        Strategy strategy = new(TestHost.NewId(), 1, agentId, ownerId, "Plan", "value", summary, "{}", context ?? Context.Any, null, [], host.Time.GetUtcNow(), null);
        await host.Strategies.PublishAsync(strategy, ContentHash.Of("1"u8), Ct);
        return strategy;
    }

    private static async Task<Learning> LearningAsync(TestHost host, QxId agentId, QxId ownerId, string condition)
    {
        Learning learning = new(TestHost.NewId(), agentId, ownerId, Context.Any, condition, new ParameterAdjustment(StrategyParameter.MaxWeightPct, new MetricValue(-1_000_000)), LearningDirection.Conservative, [TestHost.NewId()], host.Time.GetUtcNow());
        await host.Learnings.PublishAsync(learning, ContentHash.Of("l"u8), Ct);
        return learning;
    }

    private static async Task<QxId> ThesisAsync(TestHost host, QxId agentId, VersionRef strategy, string summary, params ClaimInput[] claims)
    {
        QxResult<Quorix.Application.Writes.WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy, claims) with { Summary = summary }));
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        return result.Value.Node.Id;
    }

    /// <summary>Publishes a thesis on <paramref name="instrument"/>, whose summary holds the word "moat".</summary>
    private static async Task OnAsync(TestHost host, QxId agentId, QxId ownerId, InstrumentRef instrument)
    {
        QxId published = await ThesisAsync(host, agentId, (await StrategyAsync(host, agentId, ownerId, "It holds.")).Ref, "It has a base.");
        Thesis thesis = (await host.Theses.GetAsync(published, null, Ct))! with { Id = TestHost.NewId(), Instrument = instrument, Summary = "It has a moat." };
        await host.Theses.PublishAsync(thesis, ContentHash.Of("on"u8), Ct);
    }

    private static async Task SanctionAsync(TestHost host, NodeRef subject, SanctionStep step)
    {
        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        DateTimeOffset now = host.Time.GetUtcNow();
        DateTimeOffset? endsAt = step is SanctionStep.ContentQuarantine ? now.AddDays(2) : null;
        EnforcementAction action = new(TestHost.NewId(), subject, step, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], now, endsAt, AppealState.None, null);
        (await host.Enforcement.AppendAsync(action, Ct)).ShouldBe(WriteOutcome.Created);
    }
}
