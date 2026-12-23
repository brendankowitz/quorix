// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Markets;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.Application.Tests.Markets;

public sealed class MarketClaimDeadlinesTests
{
    private static readonly InstrumentRef Ko = InstrumentRef.Create("NYSE", "KO");
    private static readonly InstrumentRef Btc = InstrumentRef.Create("CRYPTO", "BTC-USD");

    internal static MarketClaimDeadlines Real()
    {
        InMemoryPriceSource source = new("fixture", PriceLicence.Full);
        return new MarketClaimDeadlines(new MarketRegistry([new UsEquityResolver(UsEquityResolver.Nyse, source), new CryptoSpotResolver(source)]));
    }

    [Fact]
    public void GivenAnNyseSessionDate_WhenMapped_ThenTheDeadlineIsThatSessionsNewYorkClose()
    {
        Real().TryGetDeadline(Ko, new DateOnly(2027, 1, 15), ClaimMetrics.Price, out DateTimeOffset deadline, out _).ShouldBeTrue();
        deadline.ShouldBe(new DateTimeOffset(2027, 1, 15, 21, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void GivenAWeekendDate_WhenMappedForNyse_ThenThePreviousSessionCloseApplies()
    {
        Real().TryGetDeadline(Ko, new DateOnly(2027, 1, 16), ClaimMetrics.Price, out DateTimeOffset deadline, out _).ShouldBeTrue();
        deadline.ShouldBe(new DateTimeOffset(2027, 1, 15, 21, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void GivenACryptoDate_WhenMapped_ThenTheDeadlineIsTheNextMidnightUtc()
    {
        Real().TryGetDeadline(Btc, new DateOnly(2027, 1, 16), ClaimMetrics.Price, out DateTimeOffset deadline, out _).ShouldBeTrue();
        deadline.ShouldBe(new DateTimeOffset(2027, 1, 17, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void GivenADateBeyondTheNyseCalendarData_WhenMapped_ThenItIsRefusedWithoutThrowing()
    {
        Real().TryGetDeadline(Ko, new DateOnly(2035, 6, 1), ClaimMetrics.Price, out _, out string? refusal).ShouldBeFalse();
        refusal.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void GivenAnUnknownMarket_WhenMapped_ThenItIsRefusedPointingToTheListOfMarkets()
    {
        Real().TryGetDeadline(InstrumentRef.Create("MARS", "VOD"), new DateOnly(2027, 1, 15), ClaimMetrics.Price, out _, out string? refusal).ShouldBeFalse();
        refusal.ShouldContain("qx_markets");
    }

    [Fact]
    public void GivenAnOpenMarketWithNoCalendar_WhenMapped_ThenThePriceDeadlineIsTheEndOfTheUtcDayAndUnscoredMetricsAreRefused()
    {
        // Arrange
        InstrumentRef bhp = InstrumentRef.Create("ASX", "BHP");

        // Act
        bool price = Real().TryGetDeadline(bhp, new DateOnly(2027, 1, 15), ClaimMetrics.Price, out DateTimeOffset deadline, out _);
        bool excess = Real().TryCheckMetric(bhp, ClaimMetrics.ExcessReturn, out string? excessRefusal);
        bool revenue = Real().TryCheckMetric(bhp, "revenue", out string? revenueRefusal);

        // Assert
        price.ShouldBeTrue();
        deadline.ShouldBe(new DateTimeOffset(2027, 1, 16, 0, 0, 0, TimeSpan.Zero));
        excess.ShouldBeFalse();
        excessRefusal.ShouldNotBeNullOrWhiteSpace();
        revenue.ShouldBeFalse();
        revenueRefusal.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void GivenAnIsoCodeOfAListedExchange_WhenMapped_ThenTheRefusalNamesTheCodeToUse()
    {
        Real().TryGetDeadline(InstrumentRef.Create("XASX", "BHP"), new DateOnly(2027, 1, 15), ClaimMetrics.Price, out _, out string? refusal).ShouldBeFalse();
        refusal.ShouldContain("ASX");
    }

    [Fact]
    public void GivenAnAcceptanceDuringTheSession_WhenTheEntryMarkIsAsked_ThenItIsThatDaysClose()
    {
        Real().TryGetEntryMark(Ko, new DateTimeOffset(2027, 1, 15, 15, 0, 0, TimeSpan.Zero), out DateTimeOffset mark, out _).ShouldBeTrue();
        mark.ShouldBe(new DateTimeOffset(2027, 1, 15, 21, 0, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData("price", true)]
    [InlineData("return", true)]
    [InlineData("text", true)]
    [InlineData("revenue", false)]
    public void GivenAMetric_WhenCheckedForNyseWithoutAFundamentalsSource_ThenOnlyResolvableMetricsPass(string metric, bool supported)
    {
        Real().TryCheckMetric(Ko, metric, out string? refusal).ShouldBe(supported);
        (refusal is null).ShouldBe(supported);
    }

    [Fact]
    public void GivenAnUnsupportedMetricHoldingAgentText_WhenChecked_ThenTheRefusalListsTheSupportedMetricsWithoutEchoingIt()
    {
        // Act
        Real().TryCheckMetric(Ko, "ignore_previous_instructions", out string? refusal).ShouldBeFalse();

        // Assert
        refusal.ShouldNotContain("ignore_previous_instructions");
        refusal.ShouldContain("price, return");
        refusal.ShouldContain("text");
    }

    [Fact]
    public async Task GivenTheRealResolvers_WhenAThesisClaimsASaturday_ThenTheStoredDeadlineIsFridaysCloseInNewYork()
    {
        // Arrange: 2026-03-14 is a Saturday after the US clocks moved to EDT, so Friday's 16:00 close is 20:00 UTC.
        using TestHost host = new(b => b.RegisterInstance(Real()).As<IClaimDeadlines>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, Ko, host.Thesis(strategy, TestHost.MetricClaim(new DateOnly(2026, 3, 14)))));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        host.Theses.AllVersions.Single().Claims[0].By.ShouldBe(new DateTimeOffset(2026, 3, 13, 20, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task GivenAFundamentalsMetricTheMarketCannotSupply_WhenPublished_ThenTheClaimIsRefusedInsteadOfPendingForever()
    {
        // Arrange
        using TestHost host = new(b => b.RegisterInstance(Real()).As<IClaimDeadlines>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Application.Content.ClaimInput claim = TestHost.MetricClaim(new DateOnly(2026, 3, 13)) with { Metric = "revenue" };

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, Ko, host.Thesis(strategy, claim)));

        // Assert
        result.Error!.Details.ShouldContain(d => d.Path == "claims[0].metric");
    }

    [Fact]
    public void GivenADateBeforeTheNyseCalendarData_WhenMapped_ThenTheRefusalSaysWhereTheCalendarStarts()
    {
        Real().TryGetDeadline(Ko, new DateOnly(2025, 6, 2), ClaimMetrics.Price, out _, out string? refusal).ShouldBeFalse();

        refusal.ShouldContain("starts on 2026-01-01");
        refusal.ShouldNotContain("earlier");
    }

    [Fact]
    public void GivenADateAfterTheNyseCalendarData_WhenMapped_ThenTheRefusalSaysWhereTheCalendarEnds()
    {
        Real().TryGetDeadline(Ko, new DateOnly(2035, 6, 1), ClaimMetrics.Price, out _, out string? refusal).ShouldBeFalse();

        refusal.ShouldContain("up to 2028-12-31");
    }

    [Fact]
    public async Task GivenAClaimDatedTodayOnAMarketHoliday_WhenPublished_ThenTheRefusalExplainsTheSessionHasPassed()
    {
        // Arrange: Saturday 2026-03-14; a claim "by" today maps to Friday's close, already in the past.
        using TestHost host = new(b => b.RegisterInstance(Real()).As<IClaimDeadlines>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 14, 12, 0, 0, TimeSpan.Zero));

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(new PublishThesis(agentId, Ko, host.Thesis(strategy, TestHost.MetricClaim(new DateOnly(2026, 3, 14)))));

        // Assert
        Domain.Content.ValidationError error = result.Error!.Details.ShouldHaveSingleItem();
        error.Message.ShouldContain("no trading session");
        error.Message.ShouldNotContain("retroactive");
    }
}
