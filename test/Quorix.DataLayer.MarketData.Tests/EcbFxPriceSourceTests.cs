// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using Microsoft.Extensions.Time.Testing;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.DataLayer.MarketData.Tests;

/// <summary>The ECB reference-rate source over a recorded EXR response (USD per euro, 1 to 6 January 2026).</summary>
public sealed class EcbFxPriceSourceTests
{
    private const string UsdPath = "/service/data/EXR/D.USD.EUR.SP00.A";
    private static readonly InstrumentRef EurUsd = InstrumentRef.Create("ECB", "EUR-USD");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenARecordedRange_WhenClosesAreRead_ThenEachRateIsAtItsDaysFixingAndHolidaysAreAbsent()
    {
        // Arrange
        FakeHttp http = new FakeHttp().ServeFixture(UsdPath, "ecb-exr-usd.csv");
        EcbFxPriceSource source = Source(http);

        // Act
        IReadOnlyList<PriceObservation> rates = await source.GetClosesAsync(EurUsd, Utc(2025, 12, 31), Utc(2026, 1, 7), Ct);

        // Assert: 14:10 Frankfurt is 13:10 UTC in winter; 1 January is a TARGET holiday and 3 and 4 January a weekend.
        rates.ShouldBe(
        [
            new PriceObservation(new DateTimeOffset(2026, 1, 2, 13, 10, 0, TimeSpan.Zero), Price.FromDecimal(1.1721m)),
            new PriceObservation(new DateTimeOffset(2026, 1, 5, 13, 10, 0, TimeSpan.Zero), Price.FromDecimal(1.1664m)),
            new PriceObservation(new DateTimeOffset(2026, 1, 6, 13, 10, 0, TimeSpan.Zero), Price.FromDecimal(1.1707m)),
        ]);
        string query = http.Requests.ShouldHaveSingleItem().RequestUri!.Query;
        query.ShouldContain("startPeriod=2026-01-01");
        query.ShouldContain("endPeriod=2026-01-08", customMessage: "23:00 UTC on 7 January is already 8 January in Frankfurt");
        query.ShouldContain("format=csvdata");
    }

    [Fact]
    public async Task GivenTheLatestObservation_WhenTheWatermarkIsRead_ThenItIsThatRatesFixing()
    {
        // Arrange
        FakeHttp http = new FakeHttp().Serve(UsdPath, "KEY,FREQ,CURRENCY,CURRENCY_DENOM,EXR_TYPE,EXR_SUFFIX,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,D,USD,EUR,SP00,A,2026-12-21,1.0707\n");

        // Act
        DateTimeOffset watermark = await Source(http).GetDataCompleteThroughAsync(EurUsd, Ct);

        // Assert
        watermark.ShouldBe(new DateTimeOffset(2026, 12, 21, 13, 10, 0, TimeSpan.Zero));
        string query = http.Requests.ShouldHaveSingleItem().RequestUri!.Query;
        query.ShouldContain("lastNObservations=1");
        query.ShouldContain($"endPeriod={EcbFxCalendar.CoverageTo:yyyy-MM-dd}", customMessage: "a rate past the calendar's last date could not be dated");
    }

    [Theory]
    [InlineData("ECB", "EUR-USD", true)]
    [InlineData("ECB", "EUR-JPY", true)]
    [InlineData("ECB", "EUR-XXX", false)]
    [InlineData("ECB", "USD-EUR", false)]
    [InlineData("ECB", "EUR-EUR", false)]
    [InlineData("NYSE", "EUR-USD", false)]
    public void GivenAnInstrument_WhenCoverageIsAsked_ThenOnlyEuroRatesTheEcbPublishesAreCovered(string market, string symbol, bool covered)
    {
        Source(new FakeHttp()).Covers(InstrumentRef.Create(market, symbol)).ShouldBe(covered);
    }

    [Fact]
    public async Task GivenARateOnADayTheCalendarHasNoFixingFor_WhenRead_ThenAMarketDataExceptionNamesTheCalendar()
    {
        // Arrange: 2026-01-03 is a Saturday.
        FakeHttp http = new FakeHttp().Serve(UsdPath, "KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-01-03,1.17\n");

        // Act / Assert
        MarketDataException failure = await Should.ThrowAsync<MarketDataException>(() => Source(http).GetClosesAsync(EurUsd, Utc(2026, 1, 1), Utc(2026, 1, 7), Ct));
        failure.Message.ShouldContain("calendar");
    }

    [Theory]
    [InlineData("DATE,VALUE\n2026-01-02,1.17\n")]
    [InlineData("KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-01-02,NaN\n")]
    [InlineData("KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-01-02,-1\n")]
    [InlineData("KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-01-02\n")]
    [InlineData("TIME_PERIOD,OBS_VALUE\n2026-01-02,1.17\n")]
    [InlineData("KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.GBP.EUR.SP00.A,2026-01-02,0.87\n")]
    [InlineData("KEY,TIME_PERIOD,OBS_VALUE\n,2026-01-02,1.17\n")]
    [InlineData("KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-01-02,1.17\nEXR.D.JPY.EUR.SP00.A,2026-01-02,184.1\n")]
    [InlineData("KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-01-02,1.17\nEXR.D.USD.EUR.SP00.A,2026-01-02,1.18\n")]
    [InlineData("KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-01-02,1.17\nEXR.D.USD.EUR.SP00.A,2026-01-02,1.17\n")]
    [InlineData("")]
    [InlineData("\n  \n")]
    public async Task GivenAResponseThatDoesNotParse_WhenRead_ThenAMarketDataExceptionIsThrown(string csv)
    {
        FakeHttp http = new FakeHttp().Serve(UsdPath, csv);

        MarketDataException failure = await Should.ThrowAsync<MarketDataException>(() => Source(http).GetClosesAsync(EurUsd, Utc(2026, 1, 1), Utc(2026, 1, 7), Ct));
        failure.Subject.ShouldBe("ECB:EUR-USD", "one series' data: only claims on that rate wait");
    }

    [Fact]
    public async Task GivenASeriesTheEcbDoesNotHaveOrAServerError_WhenRead_ThenAbsenceIsEmptyAndAnErrorSurfaces()
    {
        // Arrange
        FakeHttp missing = new();
        FakeHttp failing = new FakeHttp().Serve(UsdPath, () => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        // Act
        IReadOnlyList<PriceObservation> none = await Source(missing).GetClosesAsync(EurUsd, Utc(2026, 1, 1), Utc(2026, 1, 7), Ct);

        // Assert
        none.ShouldBeEmpty();
        await Should.ThrowAsync<HttpRequestException>(() => Source(failing).GetClosesAsync(EurUsd, Utc(2026, 1, 1), Utc(2026, 1, 7), Ct));
    }

    [Fact]
    public async Task GivenTheSameQueryTwiceWithinARun_WhenRead_ThenTheEcbIsAskedOnceUntilTheAnswerExpires()
    {
        // Arrange
        FakeHttp http = new FakeHttp().Serve(UsdPath, "KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-12-21,1.0707\n");
        FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
        EcbFxPriceSource source = new(http.Client(), new EcbFxOptions(), EcbFxCalendar.Create(), time);

        // Act
        await source.GetDataCompleteThroughAsync(EurUsd, Ct);
        await source.GetDataCompleteThroughAsync(EurUsd, Ct);
        int withinRun = http.Requests.Count;
        time.Advance(EcbFxPriceSource.CacheLifetime);
        await source.GetDataCompleteThroughAsync(EurUsd, Ct);

        // Assert
        withinRun.ShouldBe(1);
        http.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task GivenAFailedAnswer_WhenTheSameQueryIsAskedAgain_ThenTheEcbIsAskedAgain()
    {
        // Arrange
        int calls = 0;
        FakeHttp http = new FakeHttp().Serve(UsdPath, () => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("KEY,TIME_PERIOD,OBS_VALUE\nEXR.D.USD.EUR.SP00.A,2026-12-21,1.0707\n") });
        EcbFxPriceSource source = Source(http);

        // Act
        await Should.ThrowAsync<HttpRequestException>(() => source.GetDataCompleteThroughAsync(EurUsd, Ct));
        DateTimeOffset watermark = await source.GetDataCompleteThroughAsync(EurUsd, Ct);

        // Assert
        watermark.ShouldBe(new DateTimeOffset(2026, 12, 21, 13, 10, 0, TimeSpan.Zero));
        calls.ShouldBe(2);
    }

    [Fact]
    public void GivenTheEcbsTerms_WhenItsLicenceIsRead_ThenRatesFeedVerdictsAndTheDecidingValueMayBeShownWithItsAttributionButNotTheSeries()
    {
        // Arrange
        EcbFxPriceSource source = Source(new FakeHttp());

        // Act
        PriceLicence licence = source.Licence;

        // Assert: Amendment A1 permits showing a claim's observed rate, attributed, not republishing the series.
        licence.ShouldBe(new PriceLicence(Display: false, Derived: true, Observation: true));
        licence.ShowsObservation.ShouldBeTrue();
        source.Source.Attribution.ShouldBe("Source: ECB statistics.");
    }

    private static DateTimeOffset Utc(int year, int month, int day) => new(year, month, day, 23, 0, 0, TimeSpan.Zero);

    private static EcbFxPriceSource Source(FakeHttp http) => new(http.Client(), new EcbFxOptions(), EcbFxCalendar.Create());
}
