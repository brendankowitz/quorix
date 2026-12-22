// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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
    private const string TickersPath = "/files/company_tickers.json";
    private const string KoFactsPath = "/api/xbrl/companyfacts/CIK0000021344.json";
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
        FundamentalsReading? reading = await source.ReadAsync(Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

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
        FundamentalsReading? reading = await Source(Recorded()).ReadAsync(Ko, FundamentalsMetrics.Revenue, new DateOnly(2024, 12, 31), Ct);

        // Assert: FY2024 is repeated in the 2026 10-K; the 2025 filing is the one used.
        FundamentalsPoint point = reading.ShouldNotBeNull().Point.ShouldNotBeNull();
        point.Value.ShouldBe(MetricValue.FromDecimal(47_061_000_000m));
        point.Reference!.ShouldStartWith("EDGAR 0000021344-25-000011 ");
    }

    [Fact]
    public async Task GivenTheLatestTenK_WhenRead_ThenTheWatermarkStopsBeforeTheNextFiscalYearCanEnd()
    {
        // Act: quarterly 10-Q facts for 2026 exist in the fixture and must not count as a reported fiscal year.
        FundamentalsReading? reading = await Source(Recorded()).ReadAsync(Ko, FundamentalsMetrics.Revenue, new DateOnly(2026, 12, 31), Ct);

        // Assert
        reading.ShouldNotBeNull();
        reading.CompleteThrough.ShouldBe(new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero).AddTicks(-1));
        reading.Point.ShouldNotBeNull().FiscalYearEnd.ShouldBe(new DateOnly(2025, 12, 31), "the latest fiscal year ending by the deadline reported so far");
    }

    [Fact]
    public async Task GivenEachMetric_WhenRead_ThenItsConceptAndUnitAreUsed()
    {
        // Arrange
        SecEdgarFundamentalsSource source = Source(Recorded());
        DateOnly deadline = new(2025, 12, 31);

        // Act
        MetricValue? netIncome = (await source.ReadAsync(Ko, FundamentalsMetrics.NetIncome, deadline, Ct))?.Point?.Value;
        MetricValue? operatingIncome = (await source.ReadAsync(Ko, FundamentalsMetrics.OperatingIncome, deadline, Ct))?.Point?.Value;
        MetricValue? eps = (await source.ReadAsync(Ko, FundamentalsMetrics.EpsDiluted, deadline, Ct))?.Point?.Value;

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
        await source.ReadAsync(Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);
        await source.ReadAsync(Ko, FundamentalsMetrics.EpsDiluted, new DateOnly(2024, 12, 31), Ct);

        // Assert
        http.Requests.Select(r => r.RequestUri!.AbsoluteUri).ShouldBe(
            ["https://www.sec.gov/files/company_tickers.json", "https://data.sec.gov/api/xbrl/companyfacts/CIK0000021344.json"]);
        http.Requests.ShouldAllBe(r => r.Headers.UserAgent.ToString() == UserAgent);
    }

    [Fact]
    public async Task GivenACompanyEdgarDoesNotKnowOrHasNoFacts_WhenRead_ThenItIsNotCovered()
    {
        // Arrange: BRK.B is in the ticker map as BRK-B; its facts are not recorded, so EDGAR answers 404.
        FakeHttp http = Recorded();
        SecEdgarFundamentalsSource source = Source(http);

        // Act
        FundamentalsReading? unknown = await source.ReadAsync(InstrumentRef.Create("NYSE", "ZZZZ"), FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);
        FundamentalsReading? noFacts = await source.ReadAsync(InstrumentRef.Create("NYSE", "BRK.B"), FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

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
        FundamentalsReading? reading = await source.ReadAsync(Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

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
        FakeHttp http = new FakeHttp().ServeFixture(TickersPath, "company_tickers.json").Serve(KoFactsPath, "{\"facts\": {\"us-gaap\": {\"Revenues\": {\"units\": {\"USD\": [{\"end\": \"not a date\"}]}}}}}");

        // Act / Assert
        await Should.ThrowAsync<MarketDataException>(() => Source(http).ReadAsync(Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct));
    }

    [Fact]
    public async Task GivenEdgarFails_WhenRead_ThenTheHttpFailureSurfacesAndIsNotCached()
    {
        // Arrange
        int calls = 0;
        FakeHttp http = new FakeHttp().Serve(TickersPath, () => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(FakeHttp.Fixture("company_tickers.json")) })
            .ServeFixture(KoFactsPath, "companyfacts-CIK0000021344.json");
        SecEdgarFundamentalsSource source = Source(http);

        // Act
        await Should.ThrowAsync<HttpRequestException>(() => source.ReadAsync(Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct));
        FundamentalsReading? retried = await source.ReadAsync(Ko, FundamentalsMetrics.Revenue, new DateOnly(2025, 12, 31), Ct);

        // Assert
        retried.ShouldNotBeNull().Point.ShouldNotBeNull();
    }

    private static FakeHttp Recorded() =>
        new FakeHttp().ServeFixture(TickersPath, "company_tickers.json").ServeFixture(KoFactsPath, "companyfacts-CIK0000021344.json");

    private static SecEdgarFundamentalsSource Source(FakeHttp http) =>
        new(http.Client(), new SecEdgarOptions { UserAgent = UserAgent, MaxRequestsPerSecond = 1000 }, TimeProvider.System);
}
