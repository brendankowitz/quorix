// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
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
        // Act: quarterly 10-Q facts for 2026 exist in the fixture and must not count as a reported fiscal year.
        FundamentalsReading? reading = await ReadAsync(Source(Recorded()), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 12, 31), Ct);

        // Assert
        reading.ShouldNotBeNull();
        // The next fiscal year starts on 1 January 2026 and is at least 349 days long, so it cannot end before 16 December.
        reading.CompleteThrough.ShouldBe(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero).AddTicks(-1));
        reading.Point.ShouldNotBeNull().FiscalYearEnd.ShouldBe(new DateOnly(2025, 12, 31), "the latest fiscal year ending by the deadline reported so far");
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
    public async Task GivenACompanyEdgarDoesNotKnowOrHasNoFacts_WhenRead_ThenItIsNotCovered()
    {
        // Arrange: BRK.B is in the ticker map as BRK-B; its facts are not recorded, so EDGAR answers 404.
        FakeHttp http = Recorded();
        SecEdgarFundamentalsSource source = Source(http);

        // Act
        FundamentalsReading? unknown = await ReadAsync(source, InstrumentRef.Create("NYSE", "ZZZZ"), FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);
        FundamentalsReading? noFacts = await ReadAsync(source, InstrumentRef.Create("NYSE", "BRK.B"), FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

        // Assert
        unknown.ShouldBeNull();
        noFacts.ShouldBeNull();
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
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, "{\"facts\": {\"us-gaap\": {\"Revenues\": {\"units\": {\"USD\": [{\"end\": \"not a date\"}]}}}}}");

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
            .ServeFixture(KoFactsPath, "companyfacts-CIK0000021344.json");
        SecEdgarFundamentalsSource source = Source(http);

        // Act
        await Should.ThrowAsync<HttpRequestException>(() => ReadAsync(source, Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct));
        FundamentalsReading? retried = await ReadAsync(source, Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

        // Assert
        retried.ShouldNotBeNull().Point.ShouldNotBeNull();
    }

    [Fact]
    public void GivenAShort52WeekYearAfterTheLatestTenK_WhenTheWatermarkIsSet_ThenItStopsBeforeTheShortestYearCouldEnd()
    {
        // Arrange: the latest year ends 2025-12-31; a following 350-day year (accepted as a year) ends 2026-12-16.
        DateTimeOffset completeThrough = EdgarAnnualResults.CompleteThrough(new DateOnly(2025, 12, 31));
        DateOnly start = new(2026, 1, 1);
        DateOnly shortestEnd = start.AddDays(SecEdgarFundamentalsSource.MinYearDays);

        // Assert: a deadline on the day that year could end is not yet complete.
        DateOnly.FromDateTime(completeThrough.UtcDateTime).ShouldBeLessThan(shortestEnd);
        completeThrough.ShouldBe(new DateTimeOffset(shortestEnd.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddTicks(-1));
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
        // Arrange: only a quarterly fact so far (a newly listed company before its first 10-K).
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath,
            """{"facts": {"us-gaap": {"Revenues": {"units": {"USD": [{"start": "2026-01-01", "end": "2026-03-31", "val": 1, "accn": "a", "fp": "Q1", "form": "10-Q", "filed": "2026-04-20"}]}}}}}""");

        // Act
        FundamentalsReading? reading = await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 12, 31), Ct);

        // Assert: covered, so the claim waits for the first 10-K instead of ending as unavailable.
        reading.ShouldNotBeNull();
        reading.Point.ShouldBeNull();
        reading.CompleteThrough.ShouldBe(DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task GivenACompanyThatNeverReportsTheMetric_WhenRead_ThenItIsNotCovered()
    {
        // Arrange: facts exist, but none under any revenue concept.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath,
            """{"facts": {"us-gaap": {"NetIncomeLoss": {"units": {"USD": []}}}}}""");

        // Act / Assert
        (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 12, 31), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAYearFirstReportedUnderALowerPriorityConcept_WhenALaterFilingRepeatsItUnderAHigherOne_ThenTheFirstFilingDecides()
    {
        // Arrange: FY2018 first filed under the ASC 606 contract-revenue concept (2019), repeated restated under total
        // Revenues (2020).
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"facts": {"us-gaap": {
              "Revenues": {"units": {"USD": [
                {"start": "2018-01-01", "end": "2018-12-31", "val": 999, "accn": "later", "fp": "FY", "form": "10-K", "filed": "2020-02-20"}]}},
              "RevenueFromContractWithCustomerExcludingAssessedTax": {"units": {"USD": [
                {"start": "2018-01-01", "end": "2018-12-31", "val": 100, "accn": "first", "fp": "FY", "form": "10-K", "filed": "2019-02-21"}]}}
            }}}
            """);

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
            {"facts": {"us-gaap": {
              "RevenueFromContractWithCustomerExcludingAssessedTax": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 900, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}},
              "Revenues": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 1000, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}
            }}}
            """);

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
            {"facts": {"us-gaap": {
              DILUTED
              "EarningsPerShareBasicAndDiluted": {"units": {"USD/shares": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 2.5, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}
            }}}
            """.Replace("DILUTED", diluted, StringComparison.Ordinal));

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
        (await source.IdentifyAsync(Ko, Ct)).ShouldBe("CIK0000021344");
        (await source.IdentifyAsync(InstrumentRef.Create("NYSE", "BRK.B"), Ct)).ShouldBe("CIK0001067983");
        (await source.IdentifyAsync(InstrumentRef.Create("NASDAQ", "KO"), Ct)).ShouldBeNull();
        (await source.IdentifyAsync(InstrumentRef.Create("NYSE", "DUP"), Ct)).ShouldBeNull("a ticker two companies share is not identified");
        (await source.IdentifyAsync(InstrumentRef.Create("CRYPTO", "BTC-USD"), Ct)).ShouldBeNull();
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
    public async Task GivenAYearOlderThanTheSubmissionsList_WhenRead_ThenItsPublicDateIsUnknownAndTakenAsTheYearsEnd()
    {
        // Act: the recorded list starts in February 2024, after FY2023 ended, so its announcement may be missing.
        FundamentalsReading? reading = await ReadAsync(Source(Recorded()), Ko, FundamentalsMetrics.Revenue, new DateOnly(2024, 6, 30), Ct);

        // Assert
        FundamentalsPoint point = reading.ShouldNotBeNull().Point.ShouldNotBeNull();
        point.FiscalYearEnd.ShouldBe(new DateOnly(2023, 12, 31));
        point.PublicAt.ShouldBeNull();
        point.PublicFrom.ShouldBe(new DateTimeOffset(2023, 12, 31, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task GivenAFiscalYearMissingBetweenTwoReportedOnes_WhenAClaimDueAfterItIsRead_ThenTheWatermarkStopsBeforeItAndTheOlderYearDoesNotDecide()
    {
        // Arrange: FY2024 and FY2026 are reported, FY2025 is not; a claim due 31 March 2026 is decided by FY2025.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2024-01-01", "end": "2024-12-31", "val": 100, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"},
              {"start": "2026-01-01", "end": "2026-12-31", "val": 300, "accn": "fy26", "fp": "FY", "form": "10-K", "filed": "2027-02-20"}]}}}}}
            """);
        DateOnly deadline = new(2026, 3, 31);

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, deadline, Ct)).ShouldNotBeNull();

        // Assert: pending (the watermark is before the deadline), never FY2024's value.
        reading.CompleteThrough.ShouldBe(EdgarAnnualResults.CompleteThrough(new DateOnly(2024, 12, 31)));
        reading.CompleteThrough.ShouldBeLessThan(new DateTimeOffset(deadline.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
    }

    [Fact]
    public async Task GivenContiguousYearsAfterTheDecidingOne_WhenRead_ThenTheWatermarkRunsToTheLatest()
    {
        // Arrange: a gap long before the deciding year does not hold the watermark back.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2020-01-01", "end": "2020-12-31", "val": 1, "accn": "fy20", "fp": "FY", "form": "10-K", "filed": "2021-02-20"},
              {"start": "2024-01-01", "end": "2024-12-31", "val": 100, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"},
              {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}}}}
            """);

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 3, 31), Ct)).ShouldNotBeNull();

        // Assert
        reading.Point.ShouldNotBeNull().FiscalYearEnd.ShouldBe(new DateOnly(2024, 12, 31));
        reading.CompleteThrough.ShouldBe(EdgarAnnualResults.CompleteThrough(new DateOnly(2025, 12, 31)));
    }

    [Fact]
    public async Task GivenAValueOutsideTheRangeAMetricHolds_WhenRead_ThenItIsMalformedNotAMissingYear()
    {
        // Arrange
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2024-01-01", "end": "2024-12-31", "val": 100, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"},
              {"start": "2025-01-01", "end": "2025-12-31", "val": 99999999999999999999999, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}}}}
            """);

        // Act
        MarketDataException failure = await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct));

        // Assert: one company's data, so only its claims wait.
        failure.Subject.ShouldBe("CIK0000021344");
    }

    [Theory]
    [InlineData("10-KT", false)]
    [InlineData("10-KT/A", false)]
    [InlineData("10-K/A", true)]
    [InlineData("10-K405", false)]
    public async Task GivenAYearReportedOnlyOnAnotherForm_WhenRead_ThenOnlyAnAnnualReportOrItsAmendmentDecides(string form, bool decides)
    {
        // Arrange: FY2025 lasts a full year but is filed only on the given form.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, $$$$$$"""
            {"facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2024-01-01", "end": "2024-12-31", "val": 100, "accn": "fy24", "fp": "FY", "form": "10-K", "filed": "2025-02-20"},
              {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "{{{{{{form}}}}}}", "filed": "2026-02-20"}]}}}}}
            """);

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert: otherwise FY2025 is missing, so the claim waits rather than settle on FY2024.
        reading.Point.ShouldNotBeNull().FiscalYearEnd.ShouldBe(decides ? new DateOnly(2025, 12, 31) : new DateOnly(2024, 12, 31));
        reading.CompleteThrough.ShouldBe(EdgarAnnualResults.CompleteThrough(decides ? new DateOnly(2025, 12, 31) : new DateOnly(2024, 12, 31)));
    }

    [Theory]
    [InlineData("2026-02-05", "2026-02-05T05:00:00Z")]
    [InlineData("2026-02-09", "2026-02-09T05:00:00Z")]
    [InlineData("", null)]
    [InlineData("2025-11-30", "2025-12-31T00:00:00Z")]
    public async Task GivenAResultsReleaseFiledAfterTheDayItWasMade_WhenRead_ThenTheResultIsPublicFromTheStartOfItsReportDate(string reportDate, string? publicAt)
    {
        // Arrange: FY2025's release was furnished on an 8-K filed and accepted on 9 February 2026, after the market
        // closed; its report date (the earliest event) is the day of the release. Without one, the day is unknown and the
        // result is taken as public from the year's end; one before the year ended counts from the year's end.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"facts": {"us-gaap": {"Revenues": {"units": {"USD": [
              {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, $$$$"""
            {"filings": {"recent": {
              "accessionNumber": ["fy25", "release", "q3"],
              "filingDate": ["2026-02-20", "2026-02-09", "2025-10-21"],
              "reportDate": ["2025-12-31", "{{{{reportDate}}}}", "2025-10-21"],
              "acceptanceDateTime": ["2026-02-20T14:46:32.000Z", "2026-02-09T21:30:00.000Z", "2025-10-21T10:59:07.000Z"],
              "form": ["10-K", "8-K", "8-K"],
              "items": ["", "2.02,9.01", "2.02,9.01"]}}}
            """);

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert
        reading.Point.ShouldNotBeNull().PublicAt.ShouldBe(publicAt is null ? null : DateTimeOffset.Parse(publicAt, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("2026-02-20T14:46:32.000Z", "2026-02-20T18:02:11.000Z", "fy25", 200)]
    [InlineData("2026-02-20T18:02:11.000Z", "2026-02-20T14:46:32.000Z", "fy25a", 210)]
    public async Task GivenAnAmendmentFiledTheSameDay_WhenRead_ThenTheFilingAcceptedFirstDecidesWhateverItsConcept(string original, string amendment, string accession, int value)
    {
        // Arrange: the amendment uses the higher-priority revenue concept; only EDGAR's acceptance times order the two.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"facts": {"us-gaap": {
              "RevenueFromContractWithCustomerExcludingAssessedTax": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 200, "accn": "fy25", "fp": "FY", "form": "10-K", "filed": "2026-02-20"}]}},
              "Revenues": {"units": {"USD": [
                {"start": "2025-01-01", "end": "2025-12-31", "val": 210, "accn": "fy25a", "fp": "FY", "form": "10-K/A", "filed": "2026-02-20"}]}}}}}
            """).Serve(KoSubmissionsPath, $$$$"""
            {"filings": {"recent": {
              "accessionNumber": ["fy25a", "fy25"],
              "filingDate": ["2026-02-20", "2026-02-20"],
              "reportDate": ["2025-12-31", "2025-12-31"],
              "acceptanceDateTime": ["{{{{amendment}}}}", "{{{{original}}}}"],
              "form": ["10-K/A", "10-K"],
              "items": ["", ""]}}}
            """);

        // Act
        FundamentalsReading reading = (await ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 3, 31), Ct)).ShouldNotBeNull();

        // Assert
        FundamentalsPoint point = reading.Point.ShouldNotBeNull();
        point.Value.ShouldBe(MetricValue.FromDecimal(value));
        point.Reference!.ShouldStartWith($"EDGAR {accession} ");
    }

    [Fact]
    public async Task GivenAnAmendmentFiledTheSameDayAndNoSubmissionsList_WhenRead_ThenTheClaimWaits()
    {
        // Arrange: without acceptance times the order of the two filings is unknown.
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers_exchange.json").Serve(KoFactsPath, """
            {"facts": {"us-gaap": {"Revenues": {"units": {"USD": [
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
        FakeHttp http = Recorded().Serve(KoSubmissionsPath, """{"filings": {"recent": {"accessionNumber": ["a"]}}}""");

        // Act
        MarketDataException failure = await Should.ThrowAsync<MarketDataException>(() => ReadAsync(Source(http), Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 6, 30), Ct));

        // Assert
        failure.Subject.ShouldBe("CIK0000021344");
    }

    private static FakeHttp Recorded() =>
        new FakeHttp()
            .ServeFixture(TickersPath, "company_tickers_exchange.json")
            .ServeFixture(KoFactsPath, "companyfacts-CIK0000021344.json")
            .ServeFixture(KoSubmissionsPath, "submissions-CIK0000021344.json");

    // As the resolution job does: the issuer identified (near acceptance), then read by it. Null when not identified.
    private static async Task<FundamentalsReading?> ReadAsync(SecEdgarFundamentalsSource source, InstrumentRef instrument, string metric, DateOnly deadline, CancellationToken cancellationToken) =>
        await source.IdentifyAsync(instrument, cancellationToken) is { } issuer
            ? await source.ReadAsync(issuer, metric, deadline, cancellationToken)
            : null;

    private static SecEdgarFundamentalsSource Source(FakeHttp http) =>
        new(http.Client(), new SecEdgarOptions { UserAgent = UserAgent, MaxRequestsPerSecond = 1000 }, TimeProvider.System);
}
