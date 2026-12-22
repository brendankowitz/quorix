// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
using Microsoft.Extensions.Time.Testing;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.DataLayer.MarketData.Tests;

/// <summary>
/// The EDGAR company-facts source over recorded responses (a trimmed copy of Coca-Cola's company facts and of the
/// ticker map): which value decides a fiscal year, the watermark, coverage, fair-access headers and failures.
/// </summary>
public sealed class SecEdgarFundamentalsSourceTests
{
    private const string TickersPath = "/files/company_tickers_exchange.json";
    private const string KoFactsPath = "/api/xbrl/companyfacts/CIK0000021344.json";
    private const string KoSubmissionsPath = "/submissions/CIK0000021344.json";
    private const string UserAgent = "Quorix-Test/1.0";

    private static readonly InstrumentRef Ko = InstrumentRef.Create("NYSE", "KO");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAReportedFiscalYear_WhenRevenueIsRead_ThenTheTenKValueAndItsFilingAreReturned()
    {
        // Arrange
        FakeHttp http = Recorded();
        SecEdgarFundamentalsSource source = Source(http);

        // Act
        FundamentalsReading? reading = await ReadAsync(source, Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

        // Assert
        FundamentalsPoint point = reading.ShouldNotBeNull().Point.ShouldNotBeNull();
        point.FiscalYearEnd.ShouldBe(new DateOnly(2025, 12, 31));
        point.Value.ShouldBe(MetricValue.FromDecimal(47_941_000_000m));
        point.Reference.ShouldBe("EDGAR 0001628280-26-010047 us-gaap:Revenues 10-K fiscal year ended 2025-12-31");
    }

    [Fact]
    public async Task GivenAYearRepeatedInLaterTenKs_WhenRead_ThenTheFirstFilingDecides()
    {
        // Act
        FundamentalsReading? reading = await ReadAsync(Source(Recorded()), Ko, FundamentalsMetrics.Revenue, new DateOnly(2024, 12, 31), Ct);

        // Assert: FY2024 is repeated in the 2026 10-K; the 2025 filing is the one used.
        FundamentalsPoint point = reading.ShouldNotBeNull().Point.ShouldNotBeNull();
        point.Value.ShouldBe(MetricValue.FromDecimal(47_061_000_000m));
        point.Reference!.ShouldStartWith("EDGAR 0000021344-25-000011 ");
    }

    [Fact]
    public async Task GivenTheLatestTenK_WhenRead_ThenTheWatermarkStopsBeforeTheNextFiscalYearCanEnd()
    {
        // Act: quarterly 10-Q facts for 2026 exist in the fixture and must not count as a reported fiscal year. The next
        // fiscal year starts on 1 January 2026 and is at least 349 days long, so it cannot end before 16 December.
        FundamentalsReading? before = await ReadAsync(Source(Recorded()), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 12, 15), Ct);
        FundamentalsReading? onTheDay = await ReadAsync(Source(Recorded()), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 12, 16), Ct);

        // Assert
        before.ShouldNotBeNull().CompleteThrough.ShouldBe(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero).AddTicks(-1));
        before.Point.ShouldNotBeNull().FiscalYearEnd.ShouldBe(new DateOnly(2025, 12, 31));
        onTheDay.ShouldNotBeNull().Point.ShouldBeNull("the next year may have ended; pending until its annual filing is listed");
        onTheDay.CompleteThrough.ShouldBe(DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task GivenEachMetric_WhenRead_ThenItsConceptAndUnitAreUsed()
    {
        // Arrange
        SecEdgarFundamentalsSource source = Source(Recorded());
        DateOnly deadline = new(2025, 12, 31);

        // Act
        MetricValue? netIncome = (await ReadAsync(source, Ko, FundamentalsMetrics.NetIncome, deadline, Ct))?.Point?.Value;
        MetricValue? operatingIncome = (await ReadAsync(source, Ko, FundamentalsMetrics.OperatingIncome, deadline, Ct))?.Point?.Value;
        MetricValue? eps = (await ReadAsync(source, Ko, FundamentalsMetrics.EpsDiluted, deadline, Ct))?.Point?.Value;

        // Assert
        netIncome.ShouldBe(MetricValue.FromDecimal(13_107_000_000m));
        operatingIncome.ShouldBe(MetricValue.FromDecimal(13_762_000_000m));
        eps.ShouldBe(MetricValue.FromDecimal(3.04m));
    }

    [Fact]
    public async Task GivenSeveralReads_WhenServed_ThenTheTickerMapAndFactsAreFetchedOnceWithTheConfiguredUserAgent()
    {
        // Arrange
        FakeHttp http = Recorded();
        SecEdgarFundamentalsSource source = Source(http);

        // Act
        await ReadAsync(source, Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);
        await ReadAsync(source, Ko, FundamentalsMetrics.EpsDiluted, new DateOnly(2024, 12, 31), Ct);

        // Assert
        http.Requests.Select(r => r.RequestUri!.AbsoluteUri).ShouldBe(
            ["https://www.sec.gov/files/company_tickers_exchange.json", "https://data.sec.gov/api/xbrl/companyfacts/CIK0000021344.json", "https://data.sec.gov/submissions/CIK0000021344.json"]);
        http.Requests.ShouldAllBe(r => r.Headers.UserAgent.ToString() == UserAgent);
    }

    [Fact]
    public async Task GivenACompanyEdgarDoesNotKnowOrHasNoFactsYet_WhenRead_ThenTheFirstIsNotCoveredAndTheSecondNotYetAvailable()
    {
        // Arrange: ZZZZ is not in the ticker map. BRK.B is, as BRK-B, but its facts are not recorded, so EDGAR answers
        // 404, as for a newly listed company before its first annual filing.
        FakeHttp http = Recorded();
        SecEdgarFundamentalsSource source = Source(http);

        // Act
        FundamentalsReading? unknown = await ReadAsync(source, InstrumentRef.Create("NYSE", "ZZZZ"), FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);
        FundamentalsReading? noFacts = await ReadAsync(source, InstrumentRef.Create("NYSE", "BRK.B"), FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

        // Assert
        unknown.ShouldBeNull();
        noFacts.ShouldBe(new FundamentalsReading(null, DateTimeOffset.MinValue));
        http.Requests[^1].RequestUri!.AbsolutePath.ShouldBe("/api/xbrl/companyfacts/CIK0001067983.json");
    }

    [Fact]
    public async Task GivenNoUserAgent_WhenTheSourceIsAsked_ThenItIsDisabledAndSendsNothing()
    {
        // Arrange
        FakeHttp http = Recorded();
        SecEdgarFundamentalsSource source = new(http.Client(), new SecEdgarOptions { UserAgent = null }, TimeProvider.System);

        // Act
        FundamentalsReading? reading = await ReadAsync(source, Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

        // Assert
        source.Enabled.ShouldBeFalse();
        reading.ShouldBeNull();
        http.Requests.ShouldBeEmpty();
    }

    [Fact]
    public void GivenAMetricOutsideTheMap_WhenAsked_ThenItIsNotSupported()
    {
        SecEdgarFundamentalsSource source = Source(new FakeHttp());

        source.Supports(FundamentalsMetrics.Revenue).ShouldBeTrue();
        source.Supports("gross_margin").ShouldBeFalse();
        source.Supports(ClaimMetrics.Price).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAResponseThatDoesNotParse_WhenRead_ThenAMarketDataExceptionIsThrown()
    {
        // Arrange
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, "{\"cik\": 21344, \"facts\": {\"us-gaap\": {\"Revenues\": {\"units\": {\"USD\": [{\"end\": \"not a date\"}]}}}}}");

        // Act / Assert
        await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct));
    }

    [Fact]
    public async Task GivenEdgarFails_WhenRead_ThenTheHttpFailureSurfacesAndIsNotCached()
    {
        // Arrange
        int calls = 0;
        FakeHttp http = new FakeHttp().Serve(TickersPath, () => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(FakeHttp.Fixture("company_tickers_exchange.json")) })
            .ServeFixture(KoFactsPath, "companyfacts-CIK0000021344.json")
            .ServeFixture(KoSubmissionsPath, "submissions-CIK0000021344.json");
        SecEdgarFundamentalsSource source = Source(http);

        // Act
        await Should.ThrowAsync<HttpRequestException>(() => ReadAsync(source, Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct));
        FundamentalsReading? retried = await ReadAsync(source, Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

        // Assert
        retried.ShouldNotBeNull().Point.ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenATickerMapCachedBeforeAThesisWasAccepted_WhenTheThesisIsBound_ThenTheMapIsLoadedAgainAndNeverUsedOld()
    {
        // Arrange: at 10:00 KO is Coca-Cola; by 10:30 EDGAR's map names another company for it. The third load fails.
        int loads = 0;
        string moved = """{"fields":["cik","name","ticker","exchange"],"data":[[7777777,"NEW HOLDER","KO","NYSE"]]}""";
        FakeHttp http = new FakeHttp().Serve(TickersPath, () => ++loads switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(FakeHttp.Fixture("company_tickers_exchange.json")) },
            2 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(moved) },
            _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
        });
        FakeTimeProvider time = new(new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero));
        SecEdgarFundamentalsSource source = new(http.Client(), new SecEdgarOptions { UserAgent = UserAgent, MaxRequestsPerSecond = 1000 }, time);

        // Act
        string? early = await source.IdentifyAsync(Ko, new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero), Ct);
        time.Advance(TimeSpan.FromMinutes(40));
        DateTimeOffset acceptedAfterTheLoad = new(2026, 3, 2, 10, 30, 0, TimeSpan.Zero);
        string? late = await source.IdentifyAsync(Ko, acceptedAfterTheLoad, Ct);
        string? sameRun = await source.IdentifyAsync(Ko, new DateTimeOffset(2026, 3, 2, 10, 35, 0, TimeSpan.Zero), Ct);
        time.Advance(TimeSpan.FromMinutes(5));
        Exception? failed = await Record.ExceptionAsync(() => source.IdentifyAsync(Ko, time.GetUtcNow(), Ct));

        // Assert: the map cached at 10:00 does not bind a thesis accepted at 10:30; one reload serves every thesis
        // accepted before it; a reload that fails fails the look rather than falling back.
        early.ShouldBe("CIK0000021344");
        late.ShouldBe("CIK0007777777");
        sameRun.ShouldBe("CIK0007777777");
        failed.ShouldBeOfType<HttpRequestException>();
        loads.ShouldBe(3);
    }

    [Fact]
    public async Task GivenATickerOnAnotherExchange_WhenRead_ThenTheInstrumentIsNotCoveredAndNoFactsAreFetched()
    {
        // Arrange: KO is listed on NYSE, AAPL on Nasdaq; DUP names two companies on NYSE; OTCX is not on a covered exchange.
        FakeHttp http = Recorded();
        SecEdgarFundamentalsSource source = Source(http);
        DateOnly deadline = new(2025, 12, 31);

        // Act
        FundamentalsReading? koOnNasdaq = await ReadAsync(source, InstrumentRef.Create("NASDAQ", "KO"), FundamentalsMetrics.Revenue, deadline, Ct);
        FundamentalsReading? appleOnNyse = await ReadAsync(source, InstrumentRef.Create("NYSE", "AAPL"), FundamentalsMetrics.Revenue, deadline, Ct);
        FundamentalsReading? ambiguous = await ReadAsync(source, InstrumentRef.Create("NYSE", "DUP"), FundamentalsMetrics.Revenue, deadline, Ct);
        FundamentalsReading? otc = await ReadAsync(source, InstrumentRef.Create("NYSE", "OTCX"), FundamentalsMetrics.Revenue, deadline, Ct);
        FundamentalsReading? koOnNyse = await ReadAsync(source, Ko, FundamentalsMetrics.Revenue, deadline, Ct);

        // Assert
        koOnNasdaq.ShouldBeNull();
        appleOnNyse.ShouldBeNull();
        ambiguous.ShouldBeNull();
        otc.ShouldBeNull();
        koOnNyse.ShouldNotBeNull().Point.ShouldNotBeNull();
        http.Requests.Select(r => r.RequestUri!.AbsolutePath).ShouldBe([TickersPath, KoFactsPath, KoSubmissionsPath]);
    }

    [Fact]
    public async Task GivenACompanyThatReportsTheMetricButHasNoTenKYear_WhenRead_ThenTheReadingHasNoPointAndNothingIsComplete()
    {
        // Arrange: only a quarterly fact so far (a newly listed company before its first 10-K); no submissions list.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath,
            """{"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [{"start": "2026-01-01", "end": "2026-03-31", "val": 1, "accn": "a", "fp": "Q1", "form": "10-Q", "filed": "2026-04-20"}]}}}}}""");

        // Act
        FundamentalsReading? reading = await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 12, 31), Ct);

        // Assert: covered, so the claim waits for the first 10-K instead of ending as unavailable.
        reading.ShouldNotBeNull();
        reading.Point.ShouldBeNull();
        reading.CompleteThrough.ShouldBe(DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task GivenACompanyThatHasNotReportedTheMetric_WhenRead_ThenItIsNotYetAvailableAndNoFilingsAreFetched()
    {
        // Arrange: facts exist, but none under any revenue concept yet (a company before its first annual report
        // tagging it, or one that never tags it; EDGAR cannot tell them apart).
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath,
            """{"cik": 21344, "facts": {"us-gaap": {"NetIncomeLoss": {"units": {"USD": []}}}}}""");

        // Act / Assert
        FundamentalsReading? reading = await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 12, 31), Ct);

        // Assert: no point and nothing complete, so the claim waits; the submissions list was not asked for.
        reading.ShouldBe(new FundamentalsReading(null, DateTimeOffset.MinValue));
        http.Requests.ShouldNotContain(r => r.RequestUri!.AbsolutePath == KoSubmissionsPath);
    }

    [Fact]
    public async Task GivenAYearFirstReportedUnderALowerPriorityConcept_WhenALaterFilingRepeatsItUnderAHigherOne_ThenTheFirstFilingDecides()
    {
        // Arrange: FY2018 first filed under the ASC 606 contract-revenue concept (2019) alone, as Apple and Microsoft do,
        // repeated restated under total Revenues (2020).
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {
              "Revenues": {"units": {"USD": [
                {"start": "2018-01-01", "end": "2018-12-31", "val": 999, "accn": "later", "fp": "FY", "form": "10-K", "filed": "2020-02-20"}]}},
              "RevenueFromContractWithCustomerExcludingAssessedTax": {"units": {"USD": [
                {"start": "2018-01-01", "end": "2018-12-31", "val": 100, "accn": "first", "fp": "FY", "form": "10-K", "filed": "2019-02-21"}]}}
            }}}
            """).Serve(KoSubmissionsPath, Listed(("first", "10-K", "2018-12-31", "2019-02-21T14:00:00Z"), ("later", "10-K", "2019-12-31", "2020-02-20T14:00:00Z")));

        // Act
        FundamentalsReading? reading = await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2018, 12, 31), Ct);

        // Assert
        FundamentalsPoint point = reading.ShouldNotBeNull().Point.ShouldNotBeNull();
        point.Value.ShouldBe(MetricValue.FromDecimal(100m));
        point.Reference.ShouldBe("EDGAR first us-gaap:RevenueFromContractWithCustomerExcludingAssessedTax 10-K fiscal year ended 2018-12-31");
    }

    [Fact]
    public async Task GivenOneFilingWithTotalAndContractRevenue_WhenRevenueIsRead_ThenTheTotalIncludingNonContractRevenueDecides()
    {
        // Arrange: the same 10-K reports revenue from contracts with customers (900) and total revenues, lease and
        // interest income included (1,000), for the same year.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {
              "RevenueFromContractWithCustomerExcludingAssessedTax": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 900, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}},
              "Revenues": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 1000, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}
            }}}
            """).Serve(KoSubmissionsPath, Listed(Fy25));

        // Act
        FundamentalsReading? reading = await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct);

        // Assert
        FundamentalsPoint point = reading.ShouldNotBeNull().Point.ShouldNotBeNull();
        point.Value.ShouldBe(MetricValue.FromDecimal(1000m));
        point.Reference.ShouldBe("EDGAR fy25 us-gaap:Revenues 10-K fiscal year ended 2025-12-31");
    }

    [Theory]
    [InlineData(false, "2.5", "EarningsPerShareBasicAndDiluted")] // a company with no dilution reports one figure for both
    [InlineData(true, "2.4", "EarningsPerShareDiluted")] // a filing with both: the diluted figure decides
    public async Task GivenAFilingWithTheCombinedBasicAndDilutedFigure_WhenDilutedEpsIsRead_ThenItCountsOnlyWhenTheFilingReportsNoDilutedFigure(bool withDiluted, string expected, string concept)
    {
        // Arrange
        string diluted = withDiluted
            ? """
              "EarningsPerShareDiluted": {"units": {"USD/shares": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 2.4, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}},
              """
            : string.Empty;
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {
              DILUTED
              "EarningsPerShareBasicAndDiluted": {"units": {"USD/shares": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 2.5, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}
            }}}
            """.Replace("DILUTED", diluted, StringComparison.Ordinal)).Serve(KoSubmissionsPath, Listed(Fy25));

        // Act
        FundamentalsReading? reading = await ReadAsync(Source(http), Ko, FundamentalsMetrics.EpsDiluted, new DateOnly(2026, 3, 31), Ct);

        // Assert
        FundamentalsPoint point = reading.ShouldNotBeNull().Point.ShouldNotBeNull();
        point.Value.ShouldBe(MetricValue.FromDecimal(decimal.Parse(expected, CultureInfo.InvariantCulture)));
        point.Reference.ShouldBe($"EDGAR fy25 us-gaap:{concept} 10-K fiscal year ended 2025-12-31");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"cik": 21344}""")]
    public async Task GivenCompanyFactsWithoutTheFactsObject_WhenRead_ThenItIsMalformedNotUncovered(string body)
    {
        // Arrange
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, body);

        // Act / Assert
        await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct));
    }

    [Theory]
    [InlineData("""{"data": []}""")]
    [InlineData("""{"fields": ["cik", "ticker"], "data": []}""")]
    [InlineData("""{"fields": ["cik", "name", "ticker", "exchange"]}""")]
    [InlineData("""{"fields": ["cik", "name", "ticker", "exchange"], "data": [[21344]]}""")]
    public async Task GivenATickerMapWithoutItsFields_WhenRead_ThenAMarketDataExceptionIsThrown(string body)
    {
        // Arrange
        FakeHttp http = new FakeHttp().Serve(TickersPath, body);

        // Act / Assert
        await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct));
    }

    [Fact]
    public async Task GivenAServerThatStallsAfterTheHeaders_WhenRead_ThenTheClientTimeOutEndsTheRequest()
    {
        // Arrange
        FakeHttp http = new FakeHttp().Serve(TickersPath, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) });
        using HttpClient client = http.Client();
        client.Timeout = TimeSpan.FromMilliseconds(200);
        SecEdgarFundamentalsSource source = new(client, new SecEdgarOptions { UserAgent = UserAgent, MaxRequestsPerSecond = 1000 }, TimeProvider.System);

        // Act / Assert: the time-out covers the body, so the read fails as the source instead of hanging.
        await Should.ThrowAsync<OperationCanceledException>(
            () => ReadAsync(source, Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Ct.IsCancellationRequested.ShouldBeFalse("the job's own token was not cancelled, so the job counts this as a source failure");
    }

    [Fact]
    public async Task GivenTheTickerMap_WhenInstrumentsAreIdentified_ThenEachIsItsCikOnItsOwnExchangeOnly()
    {
        // Arrange
        SecEdgarFundamentalsSource source = Source(Recorded());

        // Act / Assert
        (await source.IdentifyAsync(Ko, DateTimeOffset.MinValue, Ct)).ShouldBe("CIK0000021344");
        (await source.IdentifyAsync(InstrumentRef.Create("NYSE", "BRK.B"), DateTimeOffset.MinValue, Ct)).ShouldBe("CIK0001067983");
        (await source.IdentifyAsync(InstrumentRef.Create("NASDAQ", "KO"), DateTimeOffset.MinValue, Ct)).ShouldBeNull();
        (await source.IdentifyAsync(InstrumentRef.Create("NYSE", "DUP"), DateTimeOffset.MinValue, Ct)).ShouldBeNull("a ticker two companies share is not identified");
        (await source.IdentifyAsync(InstrumentRef.Create("CRYPTO", "BTC-USD"), DateTimeOffset.MinValue, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData("KO")]
    [InlineData("CIK21344")]
    [InlineData("CIK00000213440")]
    [InlineData("CIK0000000000")]
    public async Task GivenAnIssuerThatIsNotACik_WhenRead_ThenItIsNotCoveredAndNothingIsFetched(string issuer)
    {
        // Arrange
        FakeHttp http = Recorded();

        // Act
        FundamentalsReading? reading = await Source(http).ReadAsync(issuer, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

        // Assert
        reading.ShouldBeNull();
        http.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAResultsAnnouncementBeforeTheTenK_WhenRead_ThenTheResultIsPublicFromTheAnnouncement()
    {
        // Act: FY2024's results were announced on 11 February 2025 (8-K item 2.02, report date that day, accepted 11:59
        // UTC); the 10-K followed on 20 February. Public from the start of the report date in New York.
        FundamentalsReading? reading = await ReadAsync(Source(Recorded()), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 6, 30), Ct);

        // Assert
        FundamentalsPoint point = reading.ShouldNotBeNull().Point.ShouldNotBeNull();
        point.FiscalYearEnd.ShouldBe(new DateOnly(2024, 12, 31));
        point.PublicAt.ShouldBe(new DateTimeOffset(2025, 2, 11, 0, 0, 0, TimeSpan.FromHours(-5)));
    }

    [Fact]
    public async Task GivenAYearOlderThanTheSubmissionsList_WhenRead_ThenTheClaimIsNotSettled()
    {
        // Act: the recorded list starts in February 2024, after FY2023 ended, so filings of that year may be missing.
        FundamentalsReading? reading = await ReadAsync(Source(Recorded()), Ko, FundamentalsMetrics.Revenue, new DateOnly(2024, 6, 30), Ct);

        // Assert
        reading.ShouldNotBeNull().Point.ShouldBeNull();
        reading.CompleteThrough.ShouldBe(DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task GivenAFiscalYearMissingBetweenTwoReportedOnes_WhenAClaimDueAfterItIsRead_ThenTheWatermarkStopsBeforeItAndTheOlderYearDoesNotDecide()
    {
        // Arrange: FY2024 and FY2026 are reported, FY2025 is not; a claim due 31 March 2026 is decided by FY2025.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2024-01-01", "end": "2024-12-31", "val": 100, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"},
              {"start": "2026-01-01", "end": "2026-12-31", "val": 300, "accn": "fy26", "fp": "FY", "form": "10-K", "filed": "2027-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, Listed(("fy24", "10-K", "2024-12-31", "2025-02-20T14:00:00Z"), ("fy26", "10-K", "2026-12-31", "2027-02-20T14:00:00Z")));

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert: pending, never FY2024's value.
        reading.Point.ShouldBeNull();
        reading.CompleteThrough.ShouldBe(DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task GivenAGapLongBeforeTheDecidingYear_WhenRead_ThenTheWatermarkRunsToTheNextPeriodOfReport()
    {
        // Arrange: a gap long before the deciding year does not hold it back.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2020-01-01", "end": "2020-12-31", "val": 1, "accn": "fy20", "fp": "FY", "form": "10-K", "filed": "2021-02-20"},
              {"start": "2024-01-01", "end": "2024-12-31", "val": 100, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"},
              {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, Listed(("fy20", "10-K", "2020-12-31", "2021-02-20T14:00:00Z"), ("fy24", "10-K", "2024-12-31", "2025-02-20T14:00:00Z"), Fy25));

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 3, 31), Ct)).ShouldNotBeNull();

        // Assert
        reading.Point.ShouldNotBeNull().FiscalYearEnd.ShouldBe(new DateOnly(2024, 12, 31));
        reading.CompleteThrough.ShouldBe(new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero).AddTicks(-1));
    }

    [Fact]
    public async Task GivenAValueOutsideTheRangeAMetricHolds_WhenRead_ThenItIsMalformedNotAMissingYear()
    {
        // Arrange
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2024-01-01", "end": "2024-12-31", "val": 100, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"},
              {"start": "2025-01-01", "end": "2025-12-31", "val": 99999999999999999999999, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, Listed(("fy24", "10-K", "2024-12-31", "2025-02-20T14:00:00Z"), Fy25));

        // Act
        MarketDataException failure = await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct));

        // Assert: one company's data, so only its claims wait.
        failure.Subject.ShouldBe("CIK0000021344");
    }

    [Theory]
    [InlineData("10-K", true)]
    [InlineData("10-K/A", false)]
    [InlineData("10-KT", false)]
    [InlineData("10-KT/A", false)]
    [InlineData("10-K405", false)]
    public async Task GivenAPeriodWhoseFirstAnnualFilingIsOfAForm_WhenRead_ThenOnlyAnOriginalTenKDecides(string form, bool decides)
    {
        // Arrange: FY2025 lasts a full year; its first annual filing is on the given form.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2024-01-01", "end": "2024-12-31", "val": 100, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"},
              {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, Listed(("fy24", "10-K", "2024-12-31", "2025-02-20T14:00:00Z"), ("fy25", form, "2025-12-31", "2026-02-20T14:00:00Z")));

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert: otherwise the claim waits, never settling on FY2024.
        if (decides)
        {
            reading.Point.ShouldNotBeNull().FiscalYearEnd.ShouldBe(new DateOnly(2025, 12, 31));
        }
        else
        {
            reading.Point.ShouldBeNull();
        }
    }

    [Theory]
    [InlineData(null, "1000", "Revenues")]
    [InlineData("RevenueNotFromContractWithCustomer", "1000", "Revenues")]
    [InlineData(null, null, "RevenueFromContractWithCustomerExcludingAssessedTax")]
    [InlineData("RevenueNotFromContractWithCustomer", null, null)]
    [InlineData("LeaseIncome", null, null)]
    [InlineData("OperatingLeaseLeaseIncome", null, null)]
    [InlineData("OperatingLeaseVariableLeaseIncome", null, null)]
    [InlineData("SalesTypeAndDirectFinancingLeasesLeaseIncome", null, null)]
    [InlineData("InterestAndDividendIncomeOperating", null, null)]
    [InlineData("InterestIncomeOperating", null, null)]
    public async Task GivenAFilingWithContractRevenue_WhenRevenueIsRead_ThenItCountsAsTotalOnlyWithNoRevenuesAndNoOtherRevenueComponent(string? component, string? total, string? decides)
    {
        // Arrange: the 10-K reports contract revenue (900), and maybe total Revenues (1,000) and another revenue component (100).
        string extra = (component is null ? string.Empty : $$"""
              "{{component}}": {"units": {"USD": [{"start": "2025-01-01", "end": "2025-12-31", "val": 100, "accn": "fy25"}] } },
            """) + (total is null ? string.Empty : $$"""
              "Revenues": {"units": {"USD": [{"start": "2025-01-01", "end": "2025-12-31", "val": {{total}}, "accn": "fy25"}] } },
            """);
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {
              EXTRA
              "RevenueFromContractWithCustomerExcludingAssessedTax": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 900, "accn": "fy25"}]}}
            }}}
            """.Replace("EXTRA", extra, StringComparison.Ordinal)).Serve(KoSubmissionsPath, Listed(Fy25));

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert
        if (decides is null)
        {
            reading.Point.ShouldBeNull();
            return;
        }

        reading.Point.ShouldNotBeNull().Reference.ShouldBe($"EDGAR fy25 us-gaap:{decides} 10-K fiscal year ended 2025-12-31");
    }

    [Theory]
    [InlineData("2026-02-05", "2.02,9.01", "2026-02-05T05:00:00Z")]
    [InlineData("2026-02-09", "2.02,9.01", "2026-02-09T05:00:00Z")]
    [InlineData("", "2.02,9.01", null)]
    [InlineData("2025-11-30", "2.02,9.01", "2025-12-31T00:00:00Z")]
    [InlineData("2026-02-05", "1.01, 2.02, 9.01", "2026-02-05T05:00:00Z")] // several items, spaced
    [InlineData("2026-02-05", "1.01,9.01", "2026-02-20T14:46:32Z")] // no results item: the 10-K alone
    public async Task GivenAResultsReleaseFiledAfterTheDayItWasMade_WhenRead_ThenTheResultIsPublicFromTheStartOfItsReportDate(string reportDate, string items, string? publicAt)
    {
        // Arrange: FY2025's release was furnished on an 8-K filed and accepted on 9 February 2026, after the market
        // closed; its report date (the earliest event) is the day of the release. Without one, the day is unknown and the
        // result is taken as public from the year's end; one before the year ended counts from the year's end.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, $$$$"""
            {"cik": "0000021344", "filings": {"recent": {
              "accessionNumber": ["fy25", "release", "q3"],
              "filingDate": ["2026-02-20", "2026-02-09", "2025-10-21"],
              "reportDate": ["2025-12-31", "{{{{reportDate}}}}", "2025-10-21"],
              "acceptanceDateTime": ["2026-02-20T14:46:32.000Z", "2026-02-09T21:30:00.000Z", "2025-10-21T10:59:07.000Z"],
              "form": ["10-K", "8-K", "8-K"],
              "items": ["", "{{{{items}}}}", "2.02,9.01"]}}}
            """);

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert
        reading.Point.ShouldNotBeNull().PublicAt.ShouldBe(publicAt is null ? null : DateTimeOffset.Parse(publicAt, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("2026-02-20T14:46:32.000Z", "2026-02-20T18:02:11.000Z", "fy25", 200)]
    [InlineData("2026-02-20T18:02:11.000Z", "2026-02-20T14:46:32.000Z", null, 0)]
    public async Task GivenAnAmendmentFiledTheSameDay_WhenRead_ThenOnlyAnOriginalAcceptedFirstDecidesWhateverItsConcept(string original, string amendment, string? accession, int value)
    {
        // Arrange: the amendment uses the higher-priority revenue concept; only EDGAR's acceptance times order the two.
        // Accepted first, the amendment is not an original report, so the claim is not settled.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {
              "RevenueFromContractWithCustomerExcludingAssessedTax": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}},
              "Revenues": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 210, "accn": "fy25a", "fp": "FY", "form": "10-K/A", "filed": "2026-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, Listed(("fy25a", "10-K/A", "2025-12-31", amendment), ("fy25", "10-K", "2025-12-31", original)));

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert
        if (accession is null)
        {
            reading.Point.ShouldBeNull();
            return;
        }

        FundamentalsPoint point = reading.Point.ShouldNotBeNull();
        point.Value.ShouldBe(MetricValue.FromDecimal(value));
        point.Reference!.ShouldStartWith($"EDGAR {accession} ");
    }

    [Fact]
    public async Task GivenAnAmendmentFiledTheSameDayAndNoSubmissionsList_WhenRead_ThenTheClaimWaits()
    {
        // Arrange: without a submissions list no annual filing, and so no original report, is known.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"},
              {"start": "2025-01-01", "end": "2025-12-31", "val": 210, "accn": "fy25a", "fp": "FY", "form": "10-K/A", "filed": "2026-02-20"}]}}}}}
            """);

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert
        reading.Point.ShouldBeNull();
        reading.CompleteThrough.ShouldBe(DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task GivenOneCompanysSubmissionsThatDoNotParse_WhenRead_ThenTheFailureNamesThatIssuer()
    {
        // Arrange
        FakeHttp http = Recorded().Serve(KoSubmissionsPath, """{"cik": "0000021344", "filings": {"recent": {"accessionNumber": ["a"]}}}""");

        // Act
        MarketDataException failure = await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 6, 30), Ct));

        // Assert
        failure.Subject.ShouldBe("CIK0000021344");
    }

    private static (string Accession, string Form, string ReportDate, string Accepted) Fy25 => ("fy25", "10-K", "2025-12-31", "2026-02-20T14:46:32Z");

    [Theory]
    [InlineData("facts", "\"cik\": 21345, ")]
    [InlineData("facts", "\"cik\": \"0000021345\", ")]
    [InlineData("facts", "")]
    [InlineData("submissions", "\"cik\": \"0000021345\", ")]
    [InlineData("submissions", "\"cik\": 21345, ")]
    [InlineData("submissions", "\"cik\": \"\", ")]
    [InlineData("submissions", "")]
    public async Task GivenADocumentForAnotherCompanyOrWithoutItsCik_WhenRead_ThenOnlyThatIssuerFails(string document, string cik)
    {
        // Arrange: Coca-Cola's 10-K year, but one of the two documents names another CIK or none.
        string facts = """
            {"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2025-01-01", "end": "2025-12-31", "val": 1000, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}}}}
            """;
        string submissions = Listed(Fy25);
        if (document == "facts")
        {
            facts = facts.Replace("\"cik\": 21344, ", cik, StringComparison.Ordinal);
        }
        else
        {
            submissions = submissions.Replace("\"cik\": \"0000021344\", ", cik, StringComparison.Ordinal);
        }

        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, facts).Serve(KoSubmissionsPath, submissions);

        // Act
        MarketDataException failure = await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct));

        // Assert
        failure.Subject.ShouldBe("CIK0000021344", "one company's data: only its claims wait");
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    public async Task GivenASubmissionsListWithAFilingWhoseFormIsNotNamed_WhenRead_ThenOnlyThatIssuerFails(string form)
    {
        // Arrange: FY2024's 10-K is listed, and a later filing for a period ending in June 2025 has no form; it could be
        // a 10-KT for a transition period, which would leave a claim dated in August 2025 pending.
        string submissions = Listed(("fy24", "10-K", "2024-12-31", "2025-02-20T14:00:00Z"), ("t25", "FORM", "2025-06-30", "2025-08-20T14:00:00Z"))
            .Replace("\"FORM\"", form == "null" ? "null" : "\"\"", StringComparison.Ordinal);
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"cik": 21344, "facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2024-01-01", "end": "2024-12-31", "val": 1000, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, submissions);

        // Act
        MarketDataException failure = await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 8, 31), Ct));

        // Assert: never settled on FY2024.
        failure.Subject.ShouldBe("CIK0000021344");
    }

    // A submissions list naming the given annual filings, reaching back to 2018 with an older 8-K.
    private static string Listed(params (string Accession, string Form, string ReportDate, string Accepted)[] filings)
    {
        (string Accession, string Form, string ReportDate, string Accepted)[] all = [.. filings, ("old", "8-K", "2018-01-02", "2018-01-02T14:00:00Z")];
        static string Column(IEnumerable<string> values) => "[" + string.Join(", ", values.Select(v => "\"" + v + "\"")) + "]";
        return $$"""
            {"cik": "0000021344", "filings": {"recent": {
              "accessionNumber": {{Column(all.Select(f => f.Accession))}},
              "filingDate": {{Column(all.Select(f => f.Accepted[..10]))}},
              "reportDate": {{Column(all.Select(f => f.ReportDate))}},
              "acceptanceDateTime": {{Column(all.Select(f => f.Accepted))}},
              "form": {{Column(all.Select(f => f.Form))}},
              "items": {{Column(all.Select(_ => string.Empty))}} } } }
            """;
    }

    private static FakeHttp Recorded() =>
        new FakeHttp()
            .ServeFixture(TickersPath, "company_tickers_exchange.json")
            .ServeFixture(KoFactsPath, "companyfacts-CIK0000021344.json")
            .ServeFixture(KoSubmissionsPath, "submissions-CIK0000021344.json");

    // As the resolution job does: the issuer identified (near acceptance), then read by it. Null when not identified.
    private static async Task<FundamentalsReading?> ReadAsync(SecEdgarFundamentalsSource source, InstrumentRef instrument, string metric, DateOnly deadline, CancellationToken cancellationToken) =>
        await source.IdentifyAsync(instrument, DateTimeOffset.MinValue, cancellationToken) is { } issuer
            ? await source.ReadAsync(issuer, metric, deadline, cancellationToken)
            : null;

    private static SecEdgarFundamentalsSource Source(FakeHttp http) =>
        new(http.Client(), new SecEdgarOptions { UserAgent = UserAgent, MaxRequestsPerSecond = 1000 }, TimeProvider.System);
}
