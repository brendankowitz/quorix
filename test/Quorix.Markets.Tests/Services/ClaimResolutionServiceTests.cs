// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets.Tests.Services;

public sealed class ClaimResolutionServiceTests
{
    private static readonly DateTimeOffset AsOf = Fixtures.Utc(2030, 1, 1);

    [Fact]
    public async Task GivenManyClaimsOnOneInstrument_WhenResolved_ThenClosesAndWatermarkAreFetchedOnce()
    {
        // Arrange
        CountingSource source = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
        source.Set(Fixtures.Ko, Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 4, 10), i => 100 + i), Fixtures.Utc(2026, 4, 10, 20));
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        ClaimToResolve[] claims =
        [
            Fixtures.Item(Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 105, ClaimTest.Touch, Fixtures.Utc(2026, 3, 20, 20)), Fixtures.Ko, entry),
            Fixtures.Item(Fixtures.MakeClaim(ClaimMetrics.Return, ComparisonOp.Lt, 0, ClaimTest.At, Fixtures.Utc(2026, 4, 10, 20)), Fixtures.Ko, entry),
            Fixtures.Item(Fixtures.TextClaim(Fixtures.Utc(2026, 4, 10, 20)), Fixtures.Ko, entry),
        ];

        // Act
        ResolutionBatch batch = await new ClaimResolutionService(new MarketRegistry([resolver])).ResolveAsync(claims, AsOf, CancellationToken.None);

        // Assert
        source.CloseCalls.ShouldBe(1);
        source.WatermarkCalls.ShouldBe(1);
        batch.Failures.ShouldBeEmpty();
        batch.Resolutions.Select(r => r.Verdict).ShouldBe([Verdict.Supported, Verdict.Rejected, Verdict.Pending]);
    }

    [Fact]
    public async Task GivenAnExcessReturnClaim_WhenResolved_ThenTheBenchmarkIsFetchedAndUsed()
    {
        // Arrange
        CountingSource source = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
        DateOnly from = new(2026, 3, 9);
        DateOnly to = new(2026, 3, 13);
        source.Set(Fixtures.Ko, Fixtures.SessionCloses(resolver.Calendar, from, to, i => 100 + (i * 5)), Fixtures.Utc(2026, 3, 13, 20));
        source.Set(Fixtures.Spy, Fixtures.SessionCloses(resolver.Calendar, from, to, _ => 500), Fixtures.Utc(2026, 3, 13, 20));
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Ge, 0.2m, ClaimTest.At, Fixtures.Utc(2026, 3, 13, 20));

        // Act
        ResolutionBatch batch = await new ClaimResolutionService(new MarketRegistry([resolver])).ResolveAsync([Fixtures.Item(claim, Fixtures.Ko, entry)], AsOf, CancellationToken.None);

        // Assert: KO 100 -> 120 (+20%), SPY flat.
        batch.Resolutions.ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
    }

    [Fact]
    public async Task GivenAFundamentalsClaim_WhenResolved_ThenTheSourceIsAskedOncePerInstrumentMetricAndDate()
    {
        // Arrange
        FakeFundamentals fundamentals = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, new CountingSource(), fundamentals);
        DateTimeOffset deadline = resolver.DeadlineFor(new DateOnly(2026, 12, 31));
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        ClaimToResolve[] claims =
        [
            Fixtures.Item(Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, deadline), Fixtures.Ko, entry),
            Fixtures.Item(Fixtures.MakeClaim("revenue", ComparisonOp.Lt, 5000, ClaimTest.At, deadline), Fixtures.Ko, entry),
        ];

        // Act
        ResolutionBatch batch = await new ClaimResolutionService(new MarketRegistry([resolver])).ResolveAsync(claims, AsOf, CancellationToken.None);

        // Assert
        fundamentals.Calls.ShouldBe(1);
        batch.Resolutions.Select(r => r.Verdict).ShouldBe([Verdict.Supported, Verdict.Supported]);
    }

    [Fact]
    public async Task GivenAMarketWithoutAResolver_WhenResolved_ThenItsClaimsFailWithAPlainMessageAndOthersStillResolve()
    {
        // Arrange
        CountingSource source = new();
        CryptoSpotResolver crypto = new(source);
        source.Set(Fixtures.Eth, Fixtures.SessionCloses(crypto.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 12), _ => 2000), Fixtures.Utc(2026, 3, 12));
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9), Fixtures.P(2000));
        Claim orphan = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, Fixtures.Utc(2026, 3, 12));
        Claim ok = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Ge, 2000, ClaimTest.At, Fixtures.Utc(2026, 3, 12));

        // Act
        ResolutionBatch batch = await new ClaimResolutionService(new MarketRegistry([crypto])).ResolveAsync(
            [Fixtures.Item(orphan, Fixtures.Ko, entry), Fixtures.Item(ok, Fixtures.Eth, entry)], AsOf, CancellationToken.None);

        // Assert
        batch.Failures.ShouldHaveSingleItem().Message.ShouldContain("no resolver");
        batch.Failures[0].ClaimId.ShouldBe(orphan.Id);
        batch.Resolutions.ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
    }

    [Fact]
    public async Task GivenOneClaimWithAnUnmappableDeadline_WhenTheBatchIsResolved_ThenOnlyThatClaimFails()
    {
        // Arrange
        CountingSource source = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
        source.Set(Fixtures.Ko, Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), _ => 100), Fixtures.Utc(2026, 3, 13, 20));
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        Claim outOfCoverage = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, Fixtures.Utc(2031, 3, 14, 20));
        Claim misMapped = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, Fixtures.Utc(2026, 3, 13, 12));
        Claim fine = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Ge, 100, ClaimTest.At, Fixtures.Utc(2026, 3, 13, 20));

        // Act
        ResolutionBatch batch = await new ClaimResolutionService(new MarketRegistry([resolver])).ResolveAsync(
            [Fixtures.Item(outOfCoverage, Fixtures.Ko, entry), Fixtures.Item(misMapped, Fixtures.Ko, entry), Fixtures.Item(fine, Fixtures.Ko, entry)],
            AsOf,
            CancellationToken.None);

        // Assert
        batch.Failures.Select(f => f.ClaimId).ShouldBe([outOfCoverage.Id, misMapped.Id]);
        batch.Resolutions.ShouldHaveSingleItem().Verdict.ShouldBe(Verdict.Supported);
    }

    private sealed class CountingSource : IPriceSource
    {
        private readonly InMemoryPriceSource _inner = new("counting", PriceLicence.Full);

        public int CloseCalls { get; private set; }

        public int WatermarkCalls { get; private set; }

        public string Provider => _inner.Provider;

        public PriceLicence Licence => _inner.Licence;

        public void Set(InstrumentRef instrument, IEnumerable<PriceObservation> closes, DateTimeOffset completeThrough) =>
            _inner.Set(instrument, closes, completeThrough);

        public Task<IReadOnlyList<PriceObservation>> GetClosesAsync(InstrumentRef instrument, DateTimeOffset first, DateTimeOffset last, CancellationToken cancellationToken)
        {
            CloseCalls++;
            return _inner.GetClosesAsync(instrument, first, last, cancellationToken);
        }

        public Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken)
        {
            WatermarkCalls++;
            return _inner.GetDataCompleteThroughAsync(instrument, cancellationToken);
        }
    }

    private sealed class FakeFundamentals : IFundamentalsSource
    {
        public int Calls { get; private set; }

        public bool Supports(string metric) => metric == "revenue";

        public Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
            Task.FromResult(Fixtures.Utc(2027, 6, 1));

        public Task<FundamentalsPoint?> GetLatestFiscalYearAsync(InstrumentRef instrument, string metric, DateOnly deadline, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<FundamentalsPoint?>(new FundamentalsPoint(new DateOnly(2026, 12, 31), Quorix.Domain.Units.MetricValue.FromDecimal(1200)));
        }
    }
}
