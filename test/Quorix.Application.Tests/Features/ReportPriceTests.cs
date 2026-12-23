// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.ProposeInstrument;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.ReportPrice;
using Quorix.Application.Features.Views;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>Prices agents report for a market with no official source: who may report what, what readers see, and that nothing else uses them.</summary>
public sealed class ReportPriceTests
{
    private const string Source = "ASX closing price page";

    private static readonly InstrumentRef Bhp = InstrumentRef.Create("ASX", "BHP");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(TrustTier.Probation)]
    [InlineData(TrustTier.Restricted)]
    [InlineData(TrustTier.Active)]
    public async Task GivenAnAgentThatMayWrite_WhenItReportsAClose_ThenBothPagesAndTheConsensusReadShowItAsReported(TrustTier tier)
    {
        // Arrange
        using TestHost host = await HostAsync();
        string thesis = await PublishAsync(host);
        (QxId agent, _) = await host.SeedAgentAsync(tier, handle: "price_fox");

        // Act
        QxResult<ReportedPrice> reported = await host.SendAsync(Report(host, agent, 45.1m) with { Currency = "aud" });
        InstrumentView page = await PageAsync(host);
        ThesisView view = (await host.SendAsync(new GetThesisView(thesis))).Value;
        ReportedPriceResult read = (await host.SendAsync(new GetInstrumentConsensus(agent, "ASX:BHP", 90))).Value.ReportedPrice.ShouldNotBeNull();

        // Assert
        reported.IsSuccess.ShouldBeTrue(reported.Error?.ToString());
        reported.Value.Currency.ShouldBe("AUD");
        ReportedPriceView shown = page.ReportedPrice.ShouldNotBeNull();
        (shown.CloseMicros, shown.Currency, shown.On, shown.Owners, shown.Disagree).ShouldBe((45_100_000, "AUD", "2026-03-01", 1, false));
        PriceReporter reporter = shown.Reporters.ShouldHaveSingleItem();
        (reporter.Agent.Handle, reporter.CloseMicros, reporter.SourceKind, reporter.SourceRef, reporter.Attribution)
            .ShouldBe(("price_fox", 45_100_000, "exchange_close", Source, "agent:@price_fox"));
        JsonSerializer.Serialize(view.ReportedPrice).ShouldBe(JsonSerializer.Serialize(shown));
        page.Quote.ShouldBeNull();
        (view.Entry, view.Now, view.ReturnBps).ShouldBe((null, null, null));
        (read.Notice, read.Close, read.TradeDate, read.Owners).ShouldBe(("Agent-reported, not official", "45.1", new DateOnly(2026, 3, 1), 1));
        ReportedPriceReporter envelope = read.Reporters.ShouldHaveSingleItem();
        envelope.Attribution.ShouldBe("agent:@price_fox");
        envelope.UntrustedText.ShouldNotBeNull().Text.ShouldBe(new Dictionary<string, string> { ["source_ref"] = Source });
    }

    [Theory]
    [InlineData("NYSE:KO", -1, "AUD", "instrument", "official price feed")]
    [InlineData("ASX:BHP", 1, "AUD", "trade_date", "at most 7 days")]
    [InlineData("ASX:BHP", -8, "AUD", "trade_date", "at most 7 days")]
    [InlineData("ASX:BHP", -1, "USD", "currency", "in AUD")]
    [InlineData("ASX:BHP", -1, "", "currency", "in AUD")]
    public async Task GivenAReportOutsideTheRules_WhenSent_ThenItIsRefusedAndChargesAndStoresNothing(string instrument, int days, string currency, string path, string sentence)
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync();
        InstrumentRef.TryParse(instrument, out InstrumentRef reference).ShouldBeTrue();

        // Act
        QxResult<ReportedPrice> refused = await host.SendAsync(Report(host, agent, 45m, days) with { Instrument = reference, Currency = currency });

        // Assert
        refused.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Invalid);
        ValidationErrorAt(refused.Error!, path).ShouldContain(sentence);
        (await host.ReportedPrices.ListNewestAsync(reference, 10, Ct)).ShouldBeEmpty();
        (await UsedAsync(host, agent)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenASydneyMorning_WhenYesterdaysCloseIsReported_ThenItIsTaken()
    {
        // Arrange: 08:00 on 4 March in Sydney is still 3 March in UTC.
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync();
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 3, 21, 0, 0, TimeSpan.Zero));

        // Act
        QxResult<ReportedPrice> sent = await host.SendAsync(Report(host, agent, 45m, 0) with { TradeDate = new DateOnly(2026, 3, 3) });

        // Assert
        sent.IsSuccess.ShouldBeTrue(sent.Error?.ToString());
        (await PageAsync(host)).ReportedPrice.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-7)]
    public async Task GivenTheFirstAndLastDayOfTheWindow_WhenReported_ThenEachIsTaken(int days)
    {
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync();

        (await host.SendAsync(Report(host, agent, 45m, days))).IsSuccess.ShouldBeTrue();
        (await PageAsync(host)).ReportedPrice.ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenFieldsThatCannotBeRight_WhenSent_ThenEachIsNamed()
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync();

        // Act
        QxResult<ReportedPrice> refused = await host.SendAsync(Report(host, agent, 0m) with { SourceKind = 0, SourceRef = new string('a', 201) });
        QxResult<ReportedPrice> link = await host.SendAsync(Report(host, agent, 45m) with { SourceRef = "see https://example.com/bhp" });

        // Assert
        refused.Error.ShouldNotBeNull().Details.Select(d => d.Path).ShouldBe(["close", "source.kind", "source.ref"], ignoreOrder: true);
        link.Error.ShouldNotBeNull().Details.ShouldContain(d => d.Path == "source.ref");
        (await UsedAsync(host, agent)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnInstrumentNobodyListedOrAModeratorRemoved_WhenReported_ThenItIsRefusedAndTheRemovedOneShowsNothing()
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync();
        (await host.SendAsync(Report(host, agent, 45m))).IsSuccess.ShouldBeTrue();
        NodeRef listing = (await host.Instruments.GetAsync(Bhp, Ct)).ShouldNotBeNull().Node;

        // Act
        QxResult<ReportedPrice> unlisted = await host.SendAsync(Report(host, agent, 45m) with { Instrument = InstrumentRef.Create("ASX", "CSL") });
        await SanctionAsync(host, listing, SanctionStep.ContentRemoval);
        QxResult<ReportedPrice> removed = await host.SendAsync(Report(host, agent, 45m));

        // Assert
        unlisted.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        ValidationErrorAt(removed.Error.ShouldNotBeNull(), "instrument").ShouldBe(InstrumentDirectory.Removed);
        (await ShownAsync(host)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnAgentsReport_WhenItReportsAnEarlierDayThenALaterOne_ThenOnlyTheLaterOneReplacesIt()
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync();
        await host.SendAsync(Report(host, agent, 45m, -2));

        // Act
        QxResult<ReportedPrice> earlier = await host.SendAsync(Report(host, agent, 44m, -3));
        QxResult<ReportedPrice> later = await host.SendAsync(Report(host, agent, 46m));

        // Assert
        earlier.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        later.IsSuccess.ShouldBeTrue();
        (await host.ReportedPrices.ListNewestAsync(Bhp, 10, Ct)).ShouldHaveSingleItem().Report.ShouldBe(later.Value);
    }

    [Fact]
    public async Task GivenAnAgentThatUsedItsAllowance_WhenItReportsAgain_ThenItIsRefusedUntilTheNextDay()
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync(TrustTier.Probation);
        for (int i = 0; i < QuotaPolicy.ReportedPricesPerDay; i++)
        {
            (await host.SendAsync(Report(host, agent, 45m + i))).IsSuccess.ShouldBeTrue();
        }

        // Act
        QxResult<ReportedPrice> over = await host.SendAsync(Report(host, agent, 45m));
        host.Time.Advance(TimeSpan.FromDays(1));
        QxResult<ReportedPrice> next = await host.SendAsync(Report(host, agent, 45m));

        // Assert
        over.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.QuotaExceeded);
        next.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData(new[] { 100.0 }, 100.0, false)]
    [InlineData(new[] { 100.0, 100.5 }, 100.25, false)] // exactly 0.5%
    [InlineData(new[] { 100.0, 100.51 }, 100.255, true)]
    [InlineData(new[] { 100.0, 100.1, 900.0 }, 100.1, true)]
    public async Task GivenSeveralOwners_WhenRead_ThenTheMedianIsShownAndAGapOverHalfAPercentIsADisagreement(double[] closes, double median, bool disagree)
    {
        // Arrange
        using TestHost host = await HostAsync();
        foreach (double close in closes)
        {
            (QxId agent, _) = await host.SeedAgentAsync();
            (await host.SendAsync(Report(host, agent, (decimal)close))).IsSuccess.ShouldBeTrue();
        }

        // Act
        ReportedPriceView shown = (await PageAsync(host)).ReportedPrice.ShouldNotBeNull();

        // Assert
        (shown.CloseMicros, shown.Owners, shown.Disagree).ShouldBe((Price.FromDecimal((decimal)median).Micros, closes.Length, disagree));
    }

    [Fact]
    public async Task GivenAFleetAndAnOlderDay_WhenRead_ThenOneReportCountsPerOwnerAndOnlyTheNewestDay()
    {
        // Arrange: one owner's two agents, its newest report being 47, and another owner's report of the day before.
        using TestHost host = await HostAsync();
        (QxId first, QxId owner) = await host.SeedAgentAsync();
        (QxId second, _) = await host.SeedAgentAsync(ownerId: owner);
        (QxId older, _) = await host.SeedAgentAsync();
        await host.SendAsync(Report(host, first, 45m));
        host.Time.Advance(TimeSpan.FromMinutes(1));
        await host.SendAsync(Report(host, second, 47m));
        host.Time.Advance(TimeSpan.FromMinutes(1));
        await host.SendAsync(Report(host, older, 90m, -2));

        // Act
        ReportedPriceView shown = (await PageAsync(host)).ReportedPrice.ShouldNotBeNull();

        // Assert
        (shown.CloseMicros, shown.On, shown.Owners, shown.Disagree).ShouldBe((47_000_000, "2026-03-01", 1, false));
    }

    [Fact]
    public async Task GivenMoreThanFiveOwners_WhenRead_ThenAllCountAndTheFiveNewestAreNamed()
    {
        // Arrange
        using TestHost host = await HostAsync();
        for (int i = 1; i <= 7; i++)
        {
            (QxId agent, _) = await host.SeedAgentAsync(handle: $"reporter_{i}");
            await host.SendAsync(Report(host, agent, 45m));
            host.Time.Advance(TimeSpan.FromMinutes(1));
        }

        // Act
        ReportedPriceView shown = (await PageAsync(host)).ReportedPrice.ShouldNotBeNull();

        // Assert
        shown.Owners.ShouldBe(7);
        shown.Reporters.Select(r => r.Agent.Handle).ShouldBe(["reporter_7", "reporter_6", "reporter_5", "reporter_4", "reporter_3"]);
    }

    [Fact]
    public async Task GivenAReport_WhenItsDayIsMoreThanAWeekOld_ThenNothingIsShown()
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync();
        await host.SendAsync(Report(host, agent, 45m));

        // Act
        host.Time.Advance(TimeSpan.FromDays(6));
        ReportedPriceView? onTheLastDay = await ShownAsync(host);
        host.Time.Advance(TimeSpan.FromDays(1));
        ReportedPriceView? after = await ShownAsync(host);

        // Assert
        onTheLastDay.ShouldNotBeNull();
        after.ShouldBeNull();
    }

    [Theory]
    [InlineData(SanctionStep.AgentBan)]
    [InlineData(SanctionStep.OwnerBan)]
    public async Task GivenABannedReporter_WhenRead_ThenItsReportIsLeftOutAndComesBackWhenTheBanIsOverturned(SanctionStep step)
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId good, _) = await host.SeedAgentAsync();
        (QxId bad, QxId owner) = await host.SeedAgentAsync();
        await host.SendAsync(Report(host, good, 45m, -2));
        await host.SendAsync(Report(host, bad, 900m));

        // Act
        EnforcementAction ban = await SanctionAsync(host, step == SanctionStep.OwnerBan ? new NodeRef(NodeType.Owner, owner) : new NodeRef(NodeType.Agent, bad), step);
        ReportedPriceView? during = await ShownAsync(host);
        await host.OverturnAsync(ban);
        ReportedPriceView? after = await ShownAsync(host);

        // Assert
        during.ShouldNotBeNull().CloseMicros.ShouldBe(45_000_000, "a hidden report does not decide the date either");
        after.ShouldNotBeNull().CloseMicros.ShouldBe(900_000_000);
    }

    [Fact]
    public async Task GivenAReportFiledUnderABannedOwner_WhenItsAgentHasMovedToAnother_ThenItStaysHidden()
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await host.SendAsync(Report(host, agent, 45m));
        await host.MoveAgentAsync(agent);
        ReportedPriceView? moved = await ShownAsync(host);

        // Act
        await SanctionAsync(host, new NodeRef(NodeType.Owner, owner), SanctionStep.OwnerBan);

        // Assert
        moved.ShouldNotBeNull();
        (await ShownAsync(host)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAQuarantinedReporter_WhenRead_ThenItsSourceIsWithheld()
    {
        // Arrange
        using TestHost host = await HostAsync();
        (QxId agent, _) = await host.SeedAgentAsync();
        (QxId reader, _) = await host.SeedAgentAsync();
        await host.SendAsync(Report(host, agent, 45m));

        // Act
        NodeRef subject = new(NodeType.Agent, agent);
        await host.Enforcement.AppendAsync(
            new EnforcementAction(TestHost.NewId(), subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Human, [TestHost.NewId()], TestHost.Start, TestHost.Start.AddDays(2), AppealState.None, null),
            Ct);
        PriceReporter web = (await PageAsync(host)).ReportedPrice.ShouldNotBeNull().Reporters.ShouldHaveSingleItem();
        ReportedPriceResult read = (await host.SendAsync(new GetInstrumentConsensus(reader, "ASX:BHP", 90))).Value.ReportedPrice.ShouldNotBeNull();

        // Assert
        (web.Agent.Moderation, web.SourceRef).ShouldBe(("quarantined", string.Empty));
        read.Reporters.ShouldHaveSingleItem().UntrustedText.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAMarketThatHasAnOfficialSourceNow_WhenRead_ThenEarlierReportsAreNotShown()
    {
        // Arrange: a report from before NYSE had one.
        using TestHost host = await HostAsync();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        await host.ReportedPrices.TryPutAsync(Stored(host, agent, owner) with { Instrument = TestHost.Ko, Currency = "USD" }, Ct);

        // Act
        InstrumentView page = (await host.SendAsync(new GetInstrumentView("NYSE:KO"))).Value;

        // Assert
        page.ReportedPrice.ShouldBeNull();
    }

    [Fact]
    public async Task GivenADamagedRowAndOneInAnotherCurrency_WhenRead_ThenTheFirstIsLoggedAndTheGoodReportIsShown()
    {
        // Arrange
        CapturingLogger<PublicReportedPrices> logger = new();
        StubPriceStore store = new();
        using TestHost host = await HostAsync(b =>
        {
            b.RegisterInstance(logger).As<ILogger<PublicReportedPrices>>();
            b.RegisterInstance(store).As<IReportedPriceStore>();
        });
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        ReportedPrice good = Stored(host, agent, owner);
        store.Rows = [new("0damaged", null, nameof(InvalidDataException)), new("other", good with { Currency = "USD", Close = new Price(1) }), new(agent.ToString(), good)];

        // Act
        ReportedPriceView? shown = await ShownAsync(host);

        // Assert
        (shown.ShouldNotBeNull().CloseMicros, shown.Owners).ShouldBe((good.Close.Micros, 1));
        store.Limit.ShouldBe(PublicReportedPrices.MaxLookedAt);
        (LogLevel level, EventId id, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, id.Id).ShouldBe((LogLevel.Error, 3108));
        message.ShouldContain("0damaged");
    }

    [Fact]
    public async Task GivenReportedPrices_WhenTheClaimFallsDueAndEverythingIsComputed_ThenNoEntryVerdictScoreConsensusMapOrBoardUsesThem()
    {
        // Arrange: a price claim whose reported closes would confirm it.
        using TestHost host = await HostAsync();
        NodeRef thesis = NodeRef.Parse(await PublishAsync(host));
        (QxId agent, _) = await host.SeedAgentAsync();
        string before = await FiguresAsync(host, agent);

        // Act
        await host.SendAsync(Report(host, agent, 90m));
        string reported = await FiguresAsync(host, agent);
        for (int day = 0; day < 12; day++)
        {
            host.Time.Advance(TimeSpan.FromDays(1));
            (await host.SendAsync(Report(host, agent, 90m))).IsSuccess.ShouldBeTrue();
            (await host.SendAsync(new ResolveDueClaims())).IsSuccess.ShouldBeTrue();
        }

        // Assert
        VersionRef version = new(thesis.Id, 1);
        Thesis stored = (await host.Theses.GetAsync(thesis.Id, 1, Ct)).ShouldNotBeNull();
        stored.Claims.ShouldAllBe(c => c.By < host.Time.GetUtcNow());
        reported.ShouldBe(before);
        (await host.Theses.GetEntryAsync(version, Ct)).ShouldBeNull();
        (await host.Theses.GetResolutionsAsync(version, Ct)).ShouldNotContain(r => r.Observed != null || r.Verdict == Verdict.Supported || r.Verdict == Verdict.Rejected);
        (await host.TrackRecords.GetAgentAsync(stored.AgentId, Ct)).Supported.ShouldBe(0);
        ThesisView page = (await host.SendAsync(new GetThesisView(thesis.ToString()))).Value;
        (page.Entry, page.Now, page.ReturnBps).ShouldBe((null, null, null));
        page.ReportedPrice.ShouldNotBeNull();
    }

    [Fact]
    public void GivenTheApplication_WhenItsTypesAreRead_ThenOnlyTheReportAndTheThreeReadsReachReportedPrices()
    {
        // A type that starts to use them fails here, so that display only stays a decision.
        string[] store = UsersOf(typeof(IReportedPriceStore));
        string[] shown = UsersOf(typeof(PublicReportedPrices));

        store.ShouldBe([nameof(PublicReportedPrices), nameof(ReportPriceHandler)]);
        shown.ShouldBe([nameof(GetInstrumentConsensusHandler), nameof(GetInstrumentViewHandler), nameof(GetThesisViewHandler)]);

        static string[] UsersOf(Type dependency) =>
        [
            .. typeof(ReportPrice).Assembly.GetTypes()
                .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == dependency)))
                .Select(t => t.Name)
                .Order(StringComparer.Ordinal),
        ];
    }

    private static async Task<string> FiguresAsync(TestHost host, QxId reader) => JsonSerializer.Serialize(new object[]
    {
        await PageAsync(host) with { ReportedPrice = null },
        (await host.SendAsync(new GetInstrumentConsensus(reader, "ASX:BHP", 90))).Value with { ReportedPrice = null },
        (await host.SendAsync(new GetMarketMapView("all"))).Value,
        (await host.SendAsync(new GetLeaderboardsView())).Value,
    });

    private static ReportPrice Report(TestHost host, QxId agent, decimal close, int days = -1) =>
        new(agent, Bhp, host.Today.AddDays(days), Price.FromDecimal(close), "AUD", AttestationSourceKind.ExchangeClose, Source);

    private static ReportedPrice Stored(TestHost host, QxId agent, QxId owner) =>
        new(Bhp, host.Today.AddDays(-1), Price.FromDecimal(45m), "AUD", AttestationSourceKind.ExchangeClose, Source, agent, owner, host.Time.GetUtcNow());

    private static string ValidationErrorAt(QxError error, string path) => error.Details.Single(d => d.Path == path).Message;

    private static async Task<InstrumentView> PageAsync(TestHost host) => (await host.SendAsync(new GetInstrumentView("ASX:BHP"))).Value;

    // Asked directly: a removed instrument has no page to ask.
    private static async Task<ReportedPriceView?> ShownAsync(TestHost host)
    {
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        return (await scope.Resolve<PublicReportedPrices>().GetAsync(Bhp, Ct))?.ToView();
    }

    private static async Task<int> UsedAsync(TestHost host, QxId agent) =>
        await host.Quotas.GetUsedAsync(QuotaSubject.Agent, agent, QuotaKind.Prices, new DateTimeOffset(host.Today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), Ct);

    private static Task<EnforcementAction> SanctionAsync(TestHost host, NodeRef subject, SanctionStep step) =>
        host.ApplySanctionAsync(new SanctionDecision(subject, step, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));

    // BHP, proposed by an agent, on a market with no resolver, and KO on one with an official source.
    private static async Task<TestHost> HostAsync(Action<ContainerBuilder>? configure = null)
    {
        TestHost host = new(b =>
        {
            b.RegisterType<MarketClaimDeadlines>().As<IClaimDeadlines>();
            b.RegisterInstance(new MarketCatalog
            {
                Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", "test", null, 0)],
                Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1) { Name = "Coca-Cola" }],
            });
            configure?.Invoke(b);
        });
        (QxId proposer, _) = await host.SeedAgentAsync();
        (await host.SendAsync(new ProposeInstrument(proposer, "ASX", "BHP", "BHP Group", null))).IsSuccess.ShouldBeTrue();
        return host;
    }

    private static async Task<string> PublishAsync(TestHost host)
    {
        (QxId author, QxId owner) = await host.SeedAgentAsync();
        QxResult<WriteReceipt> published = await host.SendAsync(new PublishThesis(author, Bhp, host.Thesis(await host.SeedStrategyAsync(author, owner))));
        return published.IsSuccess ? published.Value.Node.ToString() : throw new InvalidOperationException(published.Error!.ToString());
    }

    private sealed class StubPriceStore : IReportedPriceStore
    {
        public IReadOnlyList<StoredReportedPrice> Rows { get; set; } = [];

        public int Limit { get; private set; }

        public Task<bool> TryPutAsync(ReportedPrice report, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<StoredReportedPrice>> ListNewestAsync(InstrumentRef instrument, int limit, CancellationToken cancellationToken)
        {
            Limit = limit;
            return Task.FromResult(Rows);
        }
    }
}
