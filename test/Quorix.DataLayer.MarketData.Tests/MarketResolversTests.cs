// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.DataLayer.MarketData.Tests;

/// <summary>
/// The production markets end to end over recorded responses (Amendment A1, section 7): each claim goes to the source
/// that covers it and comes back official with its attribution, or is unavailable when no free source covers it.
/// </summary>
public sealed class MarketResolversTests
{
    private static readonly DateTimeOffset AsOf = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenTheDefaultMarkets_WhenClaimsAreDispatched_ThenFundamentalsAndEuroRatesAreOfficialAndUsPricesAndCryptoAreUnavailable()
    {
        // Arrange
        FakeHttp http = new FakeHttp()
            .ServeFixture("/files/company_tickers_exchange.json", "company_tickers_exchange.json")
            .ServeFixture("/api/xbrl/companyfacts/CIK0000021344.json", "companyfacts-CIK0000021344.json")
            .ServeFixture("/submissions/CIK0000021344.json", "submissions-CIK0000021344.json")
            .ServeFixture("/service/data/EXR/D.USD.EUR.SP00.A", "ecb-exr-usd.csv");
        MarketRegistry registry = new(MarketResolvers.Create(Options(), TimeProvider.System, http.Client()));
        ClaimResolutionService service = new(registry);
        IMarketResolver nyse = Market(registry, "NYSE");
        IMarketResolver ecb = Market(registry, "ECB");
        InstrumentRef ko = InstrumentRef.Create("NYSE", "KO");
        InstrumentRef eurUsd = InstrumentRef.Create("ECB", "EUR-USD");
        Claim revenue = Claim("revenue", ComparisonOp.Gt, 47_000_000_000m, ClaimTest.At, nyse.DeadlineFor(new DateOnly(2026, 3, 31), "revenue"));
        Claim known = Claim("revenue", ComparisonOp.Gt, 47_000_000_000m, ClaimTest.At, nyse.DeadlineFor(new DateOnly(2026, 3, 31), "revenue"));
        Claim unbound = Claim("revenue", ComparisonOp.Gt, 47_000_000_000m, ClaimTest.At, nyse.DeadlineFor(new DateOnly(2026, 3, 31), "revenue"));
        string issuer = (await nyse.Fundamentals!.IdentifyAsync(ko, DateTimeOffset.MinValue, Ct)).ShouldNotBeNull();
        Claim rate = Claim(ClaimMetrics.Price, ComparisonOp.Ge, 1.17m, ClaimTest.At, ecb.DeadlineFor(new DateOnly(2026, 1, 6)));
        Claim usPrice = Claim(ClaimMetrics.Price, ComparisonOp.Gt, 50m, ClaimTest.At, nyse.DeadlineFor(new DateOnly(2026, 3, 13)));
        PriceObservation rateEntry = new(new DateTimeOffset(2026, 1, 2, 13, 10, 0, TimeSpan.Zero), Price.FromDecimal(1.1721m));

        // Act
        ResolutionBatch batch = await service.ResolveAsync(
            [
                // Accepted in January 2026: FY2025 ended, but its results were announced only on 10 February (public
                // from the start of that day in New York, 05:00 UTC).
                new ClaimToResolve(revenue, Thesis(), ko, null, issuer, new DateTimeOffset(2026, 1, 20, 15, 0, 0, TimeSpan.Zero)),
                // Accepted after the announcement: the result was public, so it is not scored.
                new ClaimToResolve(known, Thesis(), ko, null, issuer, new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero)),
                new ClaimToResolve(unbound, Thesis(), ko, null, null, new DateTimeOffset(2026, 1, 20, 15, 0, 0, TimeSpan.Zero)),
                new ClaimToResolve(rate, Thesis(), eurUsd, rateEntry),
                new ClaimToResolve(usPrice, Thesis(), ko, null),
            ],
            AsOf,
            Ct);

        // Assert
        batch.Failures.ShouldBeEmpty();
        ClaimResolution byEdgar = batch.Outcomes.Single(o => o.ClaimId == revenue.Id).Resolution.ShouldNotBeNull();
        byEdgar.Verdict.ShouldBe(Verdict.Supported);
        byEdgar.Verification.ShouldBe(ClaimVerification.ByResolver("sec-edgar", "EDGAR 0001628280-26-010047 us-gaap:Revenues 10-K fiscal year ended 2025-12-31", new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero)));
        ClaimResolution notScored = batch.Outcomes.Single(o => o.ClaimId == known.Id).Resolution.ShouldNotBeNull();
        notScored.Verdict.ShouldBe(Verdict.Inconclusive);
        notScored.Verification.Level.ShouldBe(VerificationLevel.Official);
        notScored.Verification.SourceRef.ShouldBe("EDGAR 0001628280-26-010047 us-gaap:Revenues 10-K fiscal year ended 2025-12-31: public 2026-02-10 05:00 UTC, before the thesis was accepted");
        batch.Outcomes.Single(o => o.ClaimId == unbound.Id).Outcome.ShouldBe(ResolutionOutcome.Unavailable);
        ClaimResolution byEcb = batch.Outcomes.Single(o => o.ClaimId == rate.Id).Resolution.ShouldNotBeNull();
        byEcb.Verdict.ShouldBe(Verdict.Supported, "the 6 January fixing was 1.1707");
        byEcb.Verification.Attribution.ShouldBe("ecb-fx");
        byEcb.Verification.ObservedAt.ShouldBe(new DateTimeOffset(2026, 1, 6, 13, 10, 0, TimeSpan.Zero));
        batch.Outcomes.Single(o => o.ClaimId == usPrice.Id).Outcome.ShouldBe(ResolutionOutcome.Unavailable);
        Market(registry, "CRYPTO").OfficialSourceFor(InstrumentRef.Create("CRYPTO", "BTC-USD"), ClaimMetrics.Price).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnEcbSeriesMissingAFixingBeforeItsLatest_WhenAClaimOnThatDayIsDispatched_ThenItStaysPending()
    {
        // Arrange: 5 January is missing although 6 January is published, so 2 January's 1.1721 must not decide a
        // claim on 5 January.
        string fixture = FakeHttp.Fixture("ecb-exr-usd.csv");
        string gappy = string.Join('\n', fixture.Split('\n').Where(line => !line.Contains("2026-01-05", StringComparison.Ordinal)));
        FakeHttp http = new FakeHttp().Serve("/service/data/EXR/D.USD.EUR.SP00.A", gappy);
        MarketRegistry registry = new(MarketResolvers.Create(Options(), TimeProvider.System, http.Client()));
        IMarketResolver ecb = Market(registry, "ECB");
        Claim rate = Claim(ClaimMetrics.Price, ComparisonOp.Ge, 1.17m, ClaimTest.At, ecb.DeadlineFor(new DateOnly(2026, 1, 5)));
        PriceObservation entry = new(new DateTimeOffset(2026, 1, 2, 13, 10, 0, TimeSpan.Zero), Price.FromDecimal(1.1721m));

        // Act
        ResolutionBatch batch = await new ClaimResolutionService(registry).ResolveAsync([new ClaimToResolve(rate, Thesis(), InstrumentRef.Create("ECB", "EUR-USD"), entry)], AsOf, Ct);

        // Assert
        batch.Failures.ShouldBeEmpty();
        batch.Outcomes.ShouldHaveSingleItem().Outcome.ShouldBe(ResolutionOutcome.NotYetAvailable);
    }

    private static IMarketResolver Market(MarketRegistry registry, string code) =>
        registry.TryGet(code, out IMarketResolver? resolver) ? resolver : throw new InvalidOperationException($"No market {code}.");

    private static MarketDataOptions Options() => new() { SecEdgar = new SecEdgarOptions { UserAgent = "Quorix-Test/1.0", MaxRequestsPerSecond = 1000 } };

    private static VersionRef Thesis() => new(QxId.Create(new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero), 1, 1), 1);

    private static Claim Claim(string metric, ComparisonOp op, decimal target, ClaimTest test, DateTimeOffset by) =>
        new(QxId.Create(new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero), 0, Interlocked.Increment(ref _sequence)), ClaimKind.Claim, metric, op, MetricValue.FromDecimal(target), test, by, new Probability(6000), Text: null);

    private static int _sequence;
}
