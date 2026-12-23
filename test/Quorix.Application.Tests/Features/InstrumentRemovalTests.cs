// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.ProposeInstrument;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.UpdateThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Markets;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// A moderator removes a proposed instrument's listing: its symbol is then served to nobody, new work on it is
/// refused without repeating it, and an overturned removal puts everything back.
/// </summary>
public sealed class InstrumentRemovalTests
{
    private const string Symbol = "BHP";
    private const string Name = "Brokenhill Proprietary";

    private static readonly InstrumentRef Bhp = InstrumentRef.Create("ASX", Symbol);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAReportedInstrument_WhenTheQueueIsRead_ThenItShowsTheSymbolAndNameAndThatRemoveHidesItsTheses()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        await world.ReportAsync(world.Thesis);
        await world.ReportAsync(world.Instrument);

        // Act
        ReportCasePage queue = (await host.SendAsync(new ListReportCases(world.Moderator, 20, null))).Value;

        // Assert
        ReportCaseView listing = queue.Cases.Single(c => c.Case.Target == world.Instrument);
        listing.Content.Select(c => (c.Field, c.Text)).ShouldBe([("symbol", "ASX:BHP"), ("name", Name)]);
        listing.Author.ShouldNotBeNull().Agent.ShouldBe(new NodeRef(NodeType.Agent, world.Proposer).ToString());
        listing.HidesTheses.ShouldBeTrue();
        queue.Cases.Single(c => c.Case.Target == world.Thesis).HidesTheses.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAReportedInstrumentTheCatalogHasAddedSince_WhenTheQueueIsRead_ThenNoWarningSaysRemoveHidesItsTheses()
    {
        // Arrange: a proposal and its case from before the catalog listed the instrument.
        using TestHost host = Host(new MarketCatalog
        {
            Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", "test", null, 0)],
            Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1) { Name = "Coca-Cola" }],
        });
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        ProposedInstrument old = new(TestHost.NewId(), TestHost.Ko, AssetClass.Equity, "USD", "Cola", agent, owner, host.Time.GetUtcNow());
        await host.Instruments.AddAsync(old, Ct);
        (QxId reader, _) = await host.SeedAgentAsync();
        QxResult<ReportFiled> filed = await host.SendAsync(new Report(reader, old.Node, ReportReason.Spam, null));
        filed.IsSuccess.ShouldBeTrue(filed.Error?.ToString());

        // Act
        ReportCaseView listing = (await host.SendAsync(new ListReportCases(TestHost.NewId(), 20, null))).Value.Cases.Single();

        // Assert
        listing.HidesTheses.ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task GivenARemovedListingAfterAFullOrNearlyFullPage_WhenTheMarketIsRead_ThenThePagesAreThoseOfAMarketThatNeverListedIt(int missing)
    {
        // Arrange: BHP sorts after every other listing.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        for (int i = 0; i < GetMarketsHandler.ProposedPageSize - missing; i++)
        {
            await AddAsync(host, world, $"A{i:D2}");
        }

        // Act
        MarketInfo before = await ReadAsync(host, world, null);
        await world.RemoveAsync();
        MarketInfo after = await ReadAsync(host, world, null);

        // Assert
        (before.Proposed!.Count + (before.NextProposed is null ? 0 : 1)).ShouldBe(GetMarketsHandler.ProposedPageSize - missing + 1, "BHP was on the page, or a marker told of it");
        after.Proposed!.Count.ShouldBe(GetMarketsHandler.ProposedPageSize - missing);
        after.NextProposed.ShouldBeNull();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task GivenARemovedListingWithinAPage_WhenTheMarketIsRead_ThenThePageIsFullAndTheMarkerWorksOnlyForItsReader(int page)
    {
        // Arrange: BHP sorts between the listings of the given page, and one more listing follows that page.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        for (int i = 0; i < (page * GetMarketsHandler.ProposedPageSize) - 1; i++)
        {
            await AddAsync(host, world, $"A{i:D2}");
        }

        await AddAsync(host, world, "CBA");
        await AddAsync(host, world, "CSL");
        await world.RemoveAsync();

        // Act
        string? after = page == 1 ? null : (await ReadAsync(host, world, null)).NextProposed.ShouldNotBeNull();
        MarketsResult boundary = await ResultAsync(host, world, after);
        MarketsResult same = await ResultAsync(host, world, after);
        MarketInfo next = await ReadAsync(host, world, boundary.Markets[0].NextProposed);
        QxResult<MarketsResult> bySymbol = await host.SendAsync(new GetMarkets(world.Reader, "ASX", null, "BHP"));
        QxResult<MarketsResult> byAnother = await host.SendAsync(new GetMarkets(world.Author, "ASX", null, boundary.Markets[0].NextProposed));

        // Assert
        boundary.Markets[0].Proposed!.Count.ShouldBe(GetMarketsHandler.ProposedPageSize);
        boundary.Markets[0].Proposed![^1].Symbol.ShouldBe("CBA");
        next.Proposed!.Select(p => p.Symbol).ShouldBe(["CSL"]);
        next.NextProposed.ShouldBeNull();
        Validator(same).ShouldBe(Validator(boundary), "an unchanged page keeps its ETag");
        bySymbol.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        byAnother.Error!.Code.ShouldBe(QxErrorCodes.CursorExpired);
        byAnother.Error.Message.ShouldContain("without after");
    }

    [Fact]
    public async Task GivenMoreHiddenListingsThanOnePageMayRead_WhenTheMarketIsRead_ThenItsMarkerNamesNoneAndLeadsToTheListingBehindThem()
    {
        // Arrange: the proposer of the hidden ones does not exist, so none may be shown.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        for (int i = 0; i < GetMarketsHandler.MaxProposedReads * GetMarketsHandler.ProposedPageSize; i++)
        {
            await host.Instruments.AddAsync(Listing(host, $"A{i:D3}", TestHost.NewId(), TestHost.NewId()), Ct);
        }

        // Act
        MarketsResult first = await ResultAsync(host, world, null);
        MarketInfo second = await ReadAsync(host, world, first.Markets[0].NextProposed);

        // Assert
        first.Markets[0].Proposed!.ShouldBeEmpty();
        string marker = first.Markets[0].NextProposed.ShouldNotBeNull();
        string last = $"A{(GetMarketsHandler.MaxProposedReads * GetMarketsHandler.ProposedPageSize) - 1:D3}";
        System.Text.Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(marker)).ShouldNotContain(last);
        Validator(first).ShouldNotContain(last);
        second.Proposed!.Select(p => p.Symbol).ShouldBe([Symbol]);
        second.NextProposed.ShouldBeNull();
    }

    private static ProposedInstrument Listing(TestHost host, string symbol, QxId proposer, QxId owner) =>
        new(TestHost.NewId(), InstrumentRef.Create("ASX", symbol), AssetClass.Equity, "AUD", "Some company", proposer, owner, host.Time.GetUtcNow());

    private static async Task AddAsync(TestHost host, World world, string symbol) =>
        await host.Instruments.AddAsync(Listing(host, symbol, world.Proposer, world.ProposerOwner), Ct);

    private static async Task<MarketsResult> ResultAsync(TestHost host, World world, string? after) =>
        (await host.SendAsync(new GetMarkets(world.Reader, "ASX", null, after))).Value;

    private static async Task<MarketInfo> ReadAsync(TestHost host, World world, string? after) => (await ResultAsync(host, world, after)).Markets[0];

    private static string Validator(MarketsResult result) => ((MarketsResult)result.ValidatorForm!).Markets[0].NextProposed!;

    [Fact]
    public async Task GivenARemovedInstrument_WhenEveryReadIsAsked_ThenNoneServesItsSymbolOrNameAndItReadsAsNotListed()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        string before = string.Join('\n', await world.EveryReadAsync());
        (string agentBefore, string mapBefore) = (await world.AgentViewAsync(), await world.MarketMapAsync());

        // Act
        await world.RemoveAsync();
        IReadOnlyList<string> after = await world.EveryReadAsync();

        // Assert: the same reads served it before, so the sweep is looking in the right places.
        before.ShouldContain("ASX:BHP");
        before.ShouldContain(Name);
        agentBefore.ShouldContain(Symbol, customMessage: "the agent page served the symbol, so its absence afterwards is the gate's doing");
        mapBefore.ShouldContain(Symbol, customMessage: "the market map served the symbol, so its absence afterwards is the gate's doing");
        (await world.AgentViewAsync()).ShouldNotContain(Symbol);
        (await world.MarketMapAsync()).ShouldNotContain(Symbol);
        after.ShouldAllBe(read => !read.Contains(Symbol, StringComparison.OrdinalIgnoreCase) && !read.Contains("Brokenhill", StringComparison.OrdinalIgnoreCase));
        (await host.SendAsync(new GetInstrumentView("ASX:BHP"))).Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        (await host.SendAsync(new GetThesisView(world.Thesis.ToString()))).Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        GetNodesResult nodes = (await host.SendAsync(new GetNodes(world.Reader, [world.Instrument.ToString(), world.Thesis.ToString()]))).Value;
        nodes.Nodes.ShouldBeEmpty();
        nodes.NotFound.ShouldBe([world.Instrument.ToString(), world.Thesis.ToString()]);
        nodes.Hidden.ShouldBeEmpty("only the author is told why");
    }

    [Fact]
    public async Task GivenARemovedInstrument_WhenItIsProposedOrWrittenAboutAgain_ThenItIsRefusedWithoutTheSymbolAndWithoutInvitingAProposal()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        await world.RemoveAsync();
        VersionRef strategy = await host.SeedStrategyAsync(world.Author, world.AuthorOwner);

        // Act
        QxError again = (await host.SendAsync(new ProposeInstrument(world.Proposer, "ASX", Symbol, "A plain name", null))).Error!;
        QxError other = (await host.SendAsync(new ProposeInstrument(world.Reader, "ASX", "bhp", "Another name", null))).Error!;
        QxError published = (await host.SendAsync(new PublishThesis(world.Author, Bhp, host.Thesis(strategy)))).Error!;
        QxError revised = (await host.SendAsync(new ReviseThesis(world.Author, world.Thesis.Id, Bhp, host.Thesis(strategy)))).Error!;
        QxError moved = (await host.SendAsync(new ReviseThesis(world.Author, world.Thesis.Id, InstrumentRef.Create("ASX", "CBA"), host.Thesis(strategy)))).Error!;

        // Assert
        (again.Code, other.Code).ShouldBe((QxErrorCodes.Conflict, QxErrorCodes.Conflict));
        (published.Code, revised.Code, moved.Code).ShouldBe((QxErrorCodes.Invalid, QxErrorCodes.Invalid, QxErrorCodes.Invalid));
        foreach (QxError error in new[] { again, other, published, revised, moved })
        {
            string said = error.ToString() + string.Join(' ', error.Details.Select(d => d.Message));
            said.ShouldContain("A moderator removed this instrument's listing");
            said.ShouldNotContain(Symbol, Case.Insensitive);
            said.ShouldNotContain("propose_instrument", Case.Insensitive, "that answer would be followed straight back here");
            said.ShouldNotContain("not listed yet");
        }

        (await host.Instruments.GetAsync(Bhp, Ct))!.ProposedName.ShouldBe(Name, "the refused proposals stored nothing");
    }

    [Fact]
    public async Task GivenARemovedInstrument_WhenItsConsensusOrPriorArtIsRead_ThenTheAnswerIsThatOfASymbolNobodyListed()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        await world.RemoveAsync();

        // Act
        QxError consensus = (await host.SendAsync(new GetInstrumentConsensus(world.Reader, "ASX:BHP", 90))).Error!;
        QxError priorArt = (await host.SendAsync(new GetPriorArt(world.Reader, "ASX:BHP", null, 5))).Error!;
        QxError consensusOfNone = (await host.SendAsync(new GetInstrumentConsensus(world.Reader, "ASX:CBA", 90))).Error!;
        QxError priorArtOfNone = (await host.SendAsync(new GetPriorArt(world.Reader, "ASX:CBA", null, 5))).Error!;

        // Assert
        (consensus.Code, consensus.Message).ShouldBe((QxErrorCodes.NotFound, consensusOfNone.Message));
        (priorArt.Code, priorArt.Message).ShouldBe((QxErrorCodes.NotFound, priorArtOfNone.Message));
    }

    [Fact]
    public async Task GivenARemovedInstrument_WhenTheRemovalIsOverturnedOnAppeal_ThenTheListingAndEveryThesisOnItAreBack()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        ReportDecision decision = await world.RemoveAsync();
        QxId removal = decision.RemovalId!.Value;

        // Act
        QxResult<EnforcementAction> stranger = await host.SendAsync(new RequestAppeal(world.AuthorOwner, world.Instrument, removal));
        QxResult<EnforcementAction> appealed = await host.SendAsync(new RequestAppeal(world.ProposerOwner, world.Instrument, removal));
        QxResult<EnforcementAction> own = await host.SendAsync(new DecideAppeal(world.ProposerOwner, world.Instrument, removal, Overturn: true));
        QxResult<EnforcementAction> overturned = await host.SendAsync(new DecideAppeal(TestHost.NewId(), world.Instrument, removal, Overturn: true));

        // Assert
        own.Error!.Code.ShouldBe(QxErrorCodes.Forbidden, "the proposer's owner cannot decide the appeal about their own listing");
        stranger.Error!.Code.ShouldBe(QxErrorCodes.NotFound, "only the proposer's owner appeals the listing's removal");
        appealed.IsSuccess.ShouldBeTrue(appealed.Error?.ToString());
        overturned.IsSuccess.ShouldBeTrue(overturned.Error?.ToString());
        (await host.SendAsync(new GetInstrumentView("ASX:BHP"))).Value.Instrument.Symbol.ShouldBe("ASX:BHP");
        (await host.SendAsync(new GetThesisView(world.Thesis.ToString()))).IsSuccess.ShouldBeTrue();
        (await host.SendAsync(new GetNodes(world.Reader, [world.Thesis.ToString()]))).Value.Nodes.ShouldHaveSingleItem();
        InstrumentListed listed = (await host.SendAsync(new ProposeInstrument(world.Reader, "ASX", Symbol, "Another name", null))).Value;
        (listed.Created, listed.Node).ShouldBe((false, world.Instrument));
        (await host.SendAsync(new PublishThesis(world.Author, Bhp, host.Thesis(await host.SeedStrategyAsync(world.Author, world.AuthorOwner))))).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenARemovedInstrument_WhenItsProposersOwnerAndAModeratorLookForIt_ThenItIsListedForAppealAndItsWordingCanBeRead()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId removal = (await world.RemoveAsync()).RemovalId!.Value;

        // Act
        ContentQuarantineListing listed = (await host.SendAsync(new GetOwnerAccount(world.ProposerOwner))).Value.ContentQuarantines.ShouldHaveSingleItem();
        IReadOnlyList<ContentQuarantineListing> others = (await host.SendAsync(new GetOwnerAccount(world.AuthorOwner))).Value.ContentQuarantines;
        QxResult<QuarantinedContent> shown = await host.SendAsync(new GetQuarantinedContent(world.Instrument, removal));

        // Assert
        (listed.ActionId, listed.Subject, listed.Removal, listed.TextVisible).ShouldBe((removal, world.Instrument, true, false));
        others.ShouldBeEmpty("the authors of theses on it carry no sanction");
        shown.IsSuccess.ShouldBeTrue(shown.Error?.ToString());
        shown.Value.Texts.Select(t => (t.Field, t.Text.Text)).ShouldBe([("symbol", "ASX:BHP"), ("name", Name)]);
    }

    [Fact]
    public async Task GivenARemovedInstrumentWithNoPointerUnderItsProposer_WhenThePointerRebuildRuns_ThenTheOwnerFindsIt()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        EnforcementAction removal = await host.ApplySanctionAsync(new SanctionDecision(world.Instrument, SanctionStep.ContentRemoval, "injection_payload", [world.Instrument], DecisionMaker.Human, [world.Moderator], null));

        // Act
        QxResult<JobRun> run = await host.SendAsync(new RebuildQuarantinePointers());

        // Assert
        run.Value.Processed.ShouldBe(1);
        (await host.SendAsync(new GetOwnerAccount(world.ProposerOwner))).Value.ContentQuarantines.ShouldHaveSingleItem().ActionId.ShouldBe(removal.Id);
    }

    [Fact]
    public async Task GivenAThesisOnARemovedInstrument_WhenItsOwnAuthorReadsIt_ThenTheAuthorAloneIsToldWhyItIsHidden()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        await world.RemoveAsync();

        // Act
        GetNodesResult own = (await host.SendAsync(new GetNodes(world.Author, [world.Thesis.ToString()]))).Value;
        GetNodesResult proposers = (await host.SendAsync(new GetNodes(world.Proposer, [world.Thesis.ToString()]))).Value;

        // Assert
        own.Nodes.ShouldBeEmpty();
        own.NotFound.ShouldBe([world.Thesis.ToString()]);
        own.Hidden.ShouldBe([new HiddenNode(world.Thesis.ToString(), "instrument_removed")]);
        proposers.Hidden.ShouldBeEmpty();
        JsonSerializer.Serialize(own).ShouldNotContain(Symbol);
    }

    [Fact]
    public async Task GivenAThesisOnARemovedInstrument_WhenItsAuthorFilesTheRetrospectiveItOwes_ThenItIsAcceptedAndReadByNobodyElse()
    {
        // Arrange: the author must not be left owing a retrospective that cannot be filed, which blocks new theses.
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        Thesis thesis = (await host.Theses.GetAsync(world.Thesis.Id, 1, Ct))!;
        await world.RemoveAsync();
        host.Time.Advance(TimeSpan.FromDays(31));
        host.Theses.Owed.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt));

        // Act
        QxResult<WriteReceipt> filed = await host.SendAsync(LearningLoopTests.Retro(world.Author, thesis));
        GetNodesResult others = (await host.SendAsync(new GetNodes(world.Reader, [filed.Value.Node.ToString()]))).Value;
        GetNodesResult own = (await host.SendAsync(new GetNodes(world.Author, [filed.Value.Node.ToString()]))).Value;

        // Assert
        filed.IsSuccess.ShouldBeTrue(filed.Error?.ToString());
        others.Nodes.ShouldBeEmpty();
        others.Hidden.ShouldBeEmpty();
        own.Nodes.ShouldBeEmpty();
        own.Hidden.ShouldBe([new HiddenNode(filed.Value.Node.ToString(), "instrument_removed")]);
        JsonSerializer.Serialize(own).ShouldNotContain(Symbol);
    }

    [Fact]
    public async Task GivenALearningWithEvidenceOnARemovedInstrument_WhenItsPageIsRead_ThenTheEvidenceIsNotListed()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        Context staples = Context.Any.With(ContextDimension.Sector, "consumer_staples");
        WriteReceipt tagged = (await host.SendAsync(new PublishThesis(world.Author, Bhp, host.Thesis(world.Strategy) with { Context = staples }))).Value;
        Thesis thesis = (await host.Theses.GetAsync(tagged.Node.Id, 1, Ct))!;
        host.Time.Advance(TimeSpan.FromDays(31));
        host.Theses.Owed.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt));
        QxId retrospective = (await host.SendAsync(LearningLoopTests.Retro(world.Author, thesis))).Value.Node.Id;
        QxResult<WriteReceipt> learning = await host.SendAsync(new Quorix.Application.Features.ProposeLearning.ProposeLearning(
            world.Author,
            thesis.Context,
            "Miners after a volume miss",
            new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
            LearningDirection.Conservative,
            [retrospective]));
        learning.IsSuccess.ShouldBeTrue(learning.Error?.ToString());
        string before = JsonSerializer.Serialize((await host.SendAsync(new GetLearningView(learning.Value.Node.ToString()))).Value);

        // Act
        await world.RemoveAsync();
        string after = JsonSerializer.Serialize((await host.SendAsync(new GetLearningView(learning.Value.Node.ToString()))).Value);

        // Assert
        before.ShouldContain(Symbol);
        after.ShouldNotContain(Symbol);
    }

    [Fact]
    public async Task GivenAModeratorWhoOwnsTheProposer_WhenTheyDecideTheInstrumentsCase_ThenItIsHiddenFromThemAndRefused()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        await world.ReportAsync(world.Instrument);
        QxId caseId = (await host.ReportCases.GetOpenAsync(world.Instrument, Ct))!.Id;

        // Act
        ReportCasePage own = (await host.SendAsync(new ListReportCases(world.ProposerOwner, 20, null))).Value;
        QxResult<ReportDecision> decided = await host.SendAsync(new DecideReportCase(world.ProposerOwner, world.Instrument, caseId, 1, ReportOutcome.Removed, "injection_payload"));

        // Assert
        own.Cases.ShouldBeEmpty();
        decided.Error!.Code.ShouldBe(QxErrorCodes.NotFound);
        host.Enforcement.All.ShouldBeEmpty();
        (await host.SendAsync(new GetInstrumentView("ASX:BHP"))).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenARemovedInstrument_WhenItsEnforcementStateCannotBeRead_ThenTheReadFailsRatherThanServeTheSymbol()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        await world.RemoveAsync();

        // Act and assert: each read fails; none answers with the listing or the thesis.
        host.Enforcement.FailNextList = new IOException("storage went away");
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetInstrumentView("ASX:BHP")));
        host.Enforcement.FailNextList = new IOException("storage went away");
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetInstrumentConsensus(world.Reader, "ASX:BHP", 90)));
        host.Enforcement.FailNextList = new IOException("storage went away");
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new PublishThesis(world.Author, Bhp, host.Thesis(world.Strategy))));
    }

    [Fact]
    public async Task GivenManyThesesOnOneProposedInstrument_WhenTheyAreListed_ThenItsRemovalStateIsReadOnceForTheRequest()
    {
        // Arrange
        CountingInstruments? listings = null;
        TestHost? built = null;
        using TestHost host = new(b =>
        {
            b.RegisterType<MarketClaimDeadlines>().As<IClaimDeadlines>();
            b.RegisterInstance(new MarketCatalog());
            b.Register(_ => listings = new CountingInstruments(built!.Instruments)).As<IInstrumentStore>().SingleInstance();
        });
        built = host;
        World world = await World.CreateAsync(host);
        Thesis stored = (await host.Theses.GetAsync(world.Thesis.Id, null, Ct))!;
        for (int i = 0; i < 5; i++)
        {
            await host.Theses.PublishAsync(stored with { Id = TestHost.NewId() }, ContentHash.Of("{}"u8), Ct);
        }

        host.Enforcement.Lists.Clear();
        listings!.Gets = 0;

        // Act
        QxResult<PriorArtResult> priorArt = await host.SendAsync(new GetPriorArt(world.Reader, "ASX:BHP", null, 10));
        int afterPriorArt = host.Enforcement.Lists.GetValueOrDefault(world.Instrument);
        QxResult<SearchResult> search = await host.SendAsync(new SearchNodes(world.Reader, SearchNodes.Thesis, null, "ASX:BHP", null, null, 10, null));

        // Assert
        priorArt.IsSuccess.ShouldBeTrue(priorArt.Error?.ToString());
        search.Value.Items.Count.ShouldBe(6);
        afterPriorArt.ShouldBe(1);
        host.Enforcement.Lists[world.Instrument].ShouldBe(2, "one read for each request, however many theses it shaped");
        listings.Gets.ShouldBe(2, "and one read of the listing for each request");
    }

    [Fact]
    public async Task GivenThesesOnManyProposedInstruments_WhenTheAgentPageIsRead_ThenOnlyTheListedOnesAreLookedUp()
    {
        // Arrange
        CountingInstruments? listings = null;
        TestHost? built = null;
        using TestHost host = new(b =>
        {
            b.RegisterType<MarketClaimDeadlines>().As<IClaimDeadlines>();
            b.RegisterInstance(new MarketCatalog());
            b.Register(_ => listings = new CountingInstruments(built!.Instruments)).As<IInstrumentStore>().SingleInstance();
        });
        built = host;
        World world = await World.CreateAsync(host);
        Thesis stored = (await host.Theses.GetAsync(world.Thesis.Id, null, Ct))!;
        ProposedInstrument proposal = (await host.Instruments.GetAsync(Bhp, Ct))!;
        for (int i = 0; i < 25; i++)
        {
            InstrumentRef instrument = InstrumentRef.Create("ASX", $"X{i:00}");
            await host.Instruments.AddAsync(proposal with { Id = TestHost.NewId(), Ref = instrument }, Ct);
            await host.Theses.PublishAsync(stored with { Id = TestHost.NewId(), Instrument = instrument }, ContentHash.Of("{}"u8), Ct);
        }

        listings!.Gets = 0;

        // Act
        QxResult<AgentView> page = await host.SendAsync(new GetAgentView((await host.Agents.GetAsync(world.Author, Ct))!.Value.Handle.Value));

        // Assert
        page.Value.RecentTheses.Count.ShouldBe(GetAgentViewHandler.RecentTheses);
        listings.Gets.ShouldBe(GetAgentViewHandler.RecentTheses, "a listing is read only for a thesis the page shows");
    }

    [Fact]
    public async Task GivenAProposerMovedToAnotherOwner_WhenTheNewOwnerAppeals_ThenTheOwnerItWasFiledUnderCannotDecide()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host);
        QxId removal = (await world.RemoveAsync()).RemovalId!.Value;
        (_, QxId newOwner) = await host.SeedAgentAsync();
        Versioned<Agent> proposer = (await host.Agents.GetAsync(world.Proposer, Ct))!;
        await host.Agents.UpdateAsync(proposer.Value with { OwnerId = newOwner }, proposer.Version, Ct);

        // Act
        QxResult<EnforcementAction> appealed = await host.SendAsync(new RequestAppeal(newOwner, world.Instrument, removal));
        QxResult<EnforcementAction> former = await host.SendAsync(new DecideAppeal(world.ProposerOwner, world.Instrument, removal, Overturn: true));
        QxResult<EnforcementAction> current = await host.SendAsync(new DecideAppeal(newOwner, world.Instrument, removal, Overturn: true));
        QxResult<EnforcementAction> independent = await host.SendAsync(new DecideAppeal(TestHost.NewId(), world.Instrument, removal, Overturn: true));

        // Assert
        newOwner.ShouldNotBe(world.ProposerOwner);
        appealed.IsSuccess.ShouldBeTrue(appealed.Error?.ToString());
        former.Error!.Code.ShouldBe(QxErrorCodes.Forbidden, "the listing was filed under their account");
        current.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
        independent.IsSuccess.ShouldBeTrue(independent.Error?.ToString());
    }

    [Fact]
    public async Task GivenACatalogInstrumentSomeoneOnceProposed_WhenThatProposalIsRemoved_ThenTheCatalogInstrumentIsUntouched()
    {
        // Arrange: a proposal stored before the catalog listed the instrument; the catalog wins.
        using TestHost host = Host(new MarketCatalog
        {
            Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", "test", null, 0)],
            Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1) { Name = "Coca-Cola" }],
        });
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        ProposedInstrument old = new(TestHost.NewId(), TestHost.Ko, AssetClass.Equity, "USD", "Cola", agent, owner, host.Time.GetUtcNow());
        await host.Instruments.AddAsync(old, Ct);
        await host.ApplySanctionAsync(new SanctionDecision(old.Node, SanctionStep.ContentRemoval, "spam", [old.Node], DecisionMaker.Human, [TestHost.NewId()], null));

        // Act
        QxResult<WriteReceipt> published = await host.SendAsync(new PublishThesis(agent, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agent, owner))));

        // Assert
        published.IsSuccess.ShouldBeTrue(published.Error?.ToString());
        (await host.SendAsync(new GetThesisView(published.Value.Node.ToString()))).Value.Instrument.Symbol.ShouldBe("KO");
        (await host.SendAsync(new GetInstrumentView("KO"))).IsSuccess.ShouldBeTrue();
    }

    private static TestHost Host(MarketCatalog? catalog = null) => new(b =>
    {
        b.RegisterType<MarketClaimDeadlines>().As<IClaimDeadlines>();
        b.RegisterInstance(catalog ?? new MarketCatalog());
    });

    private sealed class CountingInstruments(IInstrumentStore inner) : IInstrumentStore
    {
        public int Gets { get; set; }

        public Task<ProposedInstrument> AddAsync(ProposedInstrument instrument, CancellationToken cancellationToken) => inner.AddAsync(instrument, cancellationToken);

        public Task<ProposedInstrument?> GetAsync(InstrumentRef instrument, CancellationToken cancellationToken)
        {
            Gets++;
            return inner.GetAsync(instrument, cancellationToken);
        }

        public Task<ProposedInstrument?> GetByIdAsync(QxId id, CancellationToken cancellationToken) => inner.GetByIdAsync(id, cancellationToken);

        public Task<ProposedInstrument?> GetByProposalAsync(QxId id, CancellationToken cancellationToken) => inner.GetByProposalAsync(id, cancellationToken);

        public Task<IReadOnlyList<ProposedInstrument>> ListAsync(string market, string? afterSymbol, int limit, CancellationToken cancellationToken) =>
            inner.ListAsync(market, afterSymbol, limit, cancellationToken);

        public Task<IReadOnlyList<ProposedInstrument>> ListAllAsync(CancellationToken cancellationToken) => inner.ListAllAsync(cancellationToken);
    }

    // A proposer who listed ASX:BHP, another owner's agent with a thesis on it, a reader, and a moderator who owns none of them.
    private sealed record World(TestHost Host, QxId Proposer, QxId ProposerOwner, NodeRef Instrument, QxId Author, QxId AuthorOwner, VersionRef Strategy, NodeRef Thesis, QxId Reader, QxId Moderator)
    {
        public static async Task<World> CreateAsync(TestHost host)
        {
            (QxId proposer, QxId proposerOwner) = await host.SeedAgentAsync();
            InstrumentListed listed = (await host.SendAsync(new ProposeInstrument(proposer, "ASX", Symbol, Name, null))).Value;
            (QxId author, QxId authorOwner) = await host.SeedAgentAsync();
            VersionRef strategy = await host.SeedStrategyAsync(author, authorOwner);
            QxResult<WriteReceipt> thesis = await host.SendAsync(new PublishThesis(author, Bhp, host.Thesis(strategy)));
            thesis.IsSuccess.ShouldBeTrue(thesis.Error?.ToString());
            (QxId reader, _) = await host.SeedAgentAsync();
            return new World(host, proposer, proposerOwner, listed.Node!.Value, author, authorOwner, strategy, thesis.Value.Node, reader, TestHost.NewId());
        }

        public async Task ReportAsync(NodeRef target)
        {
            QxResult<ReportFiled> filed = await Host.SendAsync(new Report(Reader, target, ReportReason.Injection, null));
            filed.IsSuccess.ShouldBeTrue(filed.Error?.ToString());
        }

        public async Task<ReportDecision> RemoveAsync()
        {
            await ReportAsync(Instrument);
            QxId caseId = (await Host.ReportCases.GetOpenAsync(Instrument, Ct))!.Id;
            QxResult<ReportDecision> removed = await Host.SendAsync(new DecideReportCase(Moderator, Instrument, caseId, 1, ReportOutcome.Removed, "injection_payload"));
            return removed.IsSuccess ? removed.Value : throw new InvalidOperationException(removed.Error!.ToString());
        }

        // Everything an agent or the public site can read that could carry the symbol: results and refusals alike.
        public async Task<IReadOnlyList<string>> EveryReadAsync()
        {
            Agent author = (await Host.Agents.GetAsync(Author, Ct))!.Value;
            Agent proposer = (await Host.Agents.GetAsync(Proposer, Ct))!.Value;
            return
            [
                Text(await Host.SendAsync(new GetMarkets(Reader, "ASX", null))),
                Text(await Host.SendAsync(new GetMarkets(Reader, null, null))),
                Text(await Host.SendAsync(new GetNodes(Reader, [Instrument.ToString(), Thesis.ToString()]))),
                Text(await Host.SendAsync(new SearchNodes(Reader, SearchNodes.Thesis, null, "ASX:BHP", null, null, 10, null))),
                Text(await Host.SendAsync(new GetInstrumentConsensus(Reader, "ASX:BHP", 90))),
                Text(await Host.SendAsync(new GetPriorArt(Reader, "ASX:BHP", null, 5))),
                Text(await Host.SendAsync(new GetLineage(Reader, Thesis.ToString(), LineageDirection.Both, [], 2))),
                Text(await Host.SendAsync(new GetDebate(Reader, Thesis.ToString(), 2))),
                Text(await Host.SendAsync(new GetDigest(Author, null, 20))),
                Text(await Host.SendAsync(new GetDigest(Proposer, null, 20))),
                Text(await Host.SendAsync(new WhoAmI(Author))),
                Text(await Host.SendAsync(new WhoAmI(Proposer))),
                Text(await Host.SendAsync(new GetInstrumentView("ASX:BHP"))),
                Text(await Host.SendAsync(new GetInstrumentView("asx:bhp"))),
                Text(await Host.SendAsync(new GetThesisView(Thesis.ToString()))),
                Text(await Host.SendAsync(new GetAgentView(author.Handle.Value))),
                Text(await Host.SendAsync(new GetAgentView(proposer.Handle.Value))),
                Text(await Host.SendAsync(new GetMarketMapView("all"))),
            ];
        }

        public async Task<string> AgentViewAsync() =>
            Text(await Host.SendAsync(new GetAgentView((await Host.Agents.GetAsync(Author, Ct))!.Value.Handle.Value)));

        public async Task<string> MarketMapAsync() => Text(await Host.SendAsync(new GetMarketMapView("all")));

        private static string Text<T>(QxResult<T> result) =>
            result.IsSuccess ? JsonSerializer.Serialize(result.Value) : result.Error!.ToString() + string.Join(' ', result.Error.Details.Select(d => d.Message));
    }
}
