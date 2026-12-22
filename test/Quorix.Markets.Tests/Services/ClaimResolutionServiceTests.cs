// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Markets.Tests.Services;

public sealed class ClaimResolutionServiceTests
{
    private static readonly DateTimeOffset AsOf = Fixtures.Utc(2030, 1, 1);

    [Fact]
    public async Task GivenManyClaimsOnOneInstrument_WhenResolved_ThenClosesAndWatermarkAreFetchedOnceAndEachVerdictIsOfficial()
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
        ];

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync(claims, AsOf, CancellationToken.None);

        // Assert
        source.CloseCalls.ShouldBe(1);
        source.WatermarkCalls.ShouldBe(1);
        batch.Failures.ShouldBeEmpty();
        batch.Outcomes.Select(o => o.Outcome).ShouldBe([ResolutionOutcome.Resolved, ResolutionOutcome.Resolved]);
        batch.Outcomes.Select(o => o.Resolution!.Verdict).ShouldBe([Verdict.Supported, Verdict.Rejected]);
        ClaimVerification touched = batch.Outcomes[0].Resolution!.Verification;
        touched.Level.ShouldBe(VerificationLevel.Official);
        touched.Method.ShouldBe(VerificationMethod.Resolver);
        touched.Attribution.ShouldBe("counting");
        touched.ObservedAt.ShouldBe(Fixtures.Utc(2026, 3, 17, 20), "the first close above 105 (106) was on 2026-03-17");
        touched.SourceRef.ShouldBe("NYSE:KO close 2026-03-09 to 2026-03-17");
    }

    [Fact]
    public async Task GivenATextClaim_WhenDispatched_ThenItIsUnavailableToResolversAndNothingIsFetched()
    {
        // Arrange
        CountingSource source = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync(
            [Fixtures.Item(Fixtures.TextClaim(Fixtures.Utc(2026, 4, 10, 20)), Fixtures.Ko, null)], AsOf, CancellationToken.None);

        // Assert
        batch.Outcomes.ShouldHaveSingleItem().Outcome.ShouldBe(ResolutionOutcome.Unavailable);
        batch.Outcomes[0].Reason!.ShouldContain("jury");
        source.CloseCalls.ShouldBe(0);
    }

    [Fact]
    public async Task GivenAnExcessReturnClaim_WhenResolved_ThenTheBenchmarkIsFetchedUsedAndNamedInTheReference()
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
        ResolutionBatch batch = await Service(resolver).ResolveAsync([Fixtures.Item(claim, Fixtures.Ko, entry)], AsOf, CancellationToken.None);

        // Assert: KO 100 -> 120 (+20%), SPY flat.
        ClaimResolution resolution = batch.Outcomes.ShouldHaveSingleItem().Resolution!;
        resolution.Verdict.ShouldBe(Verdict.Supported);
        resolution.Verification.SourceRef.ShouldBe("NYSE:KO vs NYSE:SPY close 2026-03-09 to 2026-03-13");
    }

    [Fact]
    public async Task GivenFundamentalsClaimsWithoutAPriceSourceOrEntry_WhenResolved_ThenTheSourceIsAskedOnceAndTheVerdictsAreOfficial()
    {
        // Arrange
        FakeFundamentals fundamentals = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        DateTimeOffset deadline = resolver.DeadlineFor(new DateOnly(2026, 12, 31), "revenue");
        ClaimToResolve[] claims =
        [
            Fixtures.Item(Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, deadline), Fixtures.Ko, entry: null),
            Fixtures.Item(Fixtures.MakeClaim("revenue", ComparisonOp.Lt, 1100, ClaimTest.At, deadline), Fixtures.Ko, entry: null),
        ];

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync(claims, AsOf, CancellationToken.None);

        // Assert
        fundamentals.Calls.ShouldBe(1);
        batch.Outcomes.Select(o => o.Resolution!.Verdict).ShouldBe([Verdict.Supported, Verdict.Rejected]);
        ClaimResolution first = batch.Outcomes[0].Resolution!;
        first.Observed.ShouldBe(MetricValue.FromDecimal(1200));
        first.Verification.Attribution.ShouldBe("fake-fundamentals");
        first.Verification.SourceRef.ShouldBe("filing 0001 FY2026");
        first.Verification.ObservedAt.ShouldBe(Fixtures.Utc(2026, 12, 31));
    }

    [Theory]
    [InlineData(2026, 5, 31)] // a Sunday: NYSE's last close before it is 29 May
    [InlineData(2026, 12, 25)] // a holiday: NYSE's last close before it is 24 December
    [InlineData(2026, 6, 30)] // a session day
    public async Task GivenAFundamentalsClaimDatedOnAnyDay_WhenResolved_ThenTheSourceIsAskedForThatCalendarDate(int y, int m, int d)
    {
        // Arrange: the fiscal year ending on the claim's own date must count, whether or not NYSE trades that day.
        FakeFundamentals fundamentals = new() { CompleteThrough = Fixtures.Utc(2027, 12, 31) };
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        DateOnly by = new(y, m, d);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(by, "revenue"));

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([Fixtures.Item(claim, Fixtures.Ko, entry: null)], AsOf, CancellationToken.None);

        // Assert
        fundamentals.Deadlines.ShouldBe([by]);
        batch.Failures.ShouldBeEmpty();
        batch.Outcomes.ShouldHaveSingleItem().Resolution.ShouldNotBeNull().Verification.Level.ShouldBe(VerificationLevel.Official);
    }

    [Fact]
    public async Task GivenAFundamentalsClaimWithoutABoundIssuer_WhenResolved_ThenItIsUnavailableAndTheSourceIsNotAsked()
    {
        // Arrange: no issuer was established near acceptance; today's ticker map may name another company.
        FakeFundamentals fundamentals = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2026, 12, 31), "revenue"));

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([Fixtures.Item(claim, Fixtures.Ko, null) with { Issuer = null }], AsOf, CancellationToken.None);

        // Assert
        batch.Outcomes.ShouldHaveSingleItem().Outcome.ShouldBe(ResolutionOutcome.Unavailable);
        fundamentals.Calls.ShouldBe(0);
    }

    [Theory]
    [InlineData(-1, Verdict.Supported)]
    [InlineData(0, Verdict.Inconclusive)]
    [InlineData(1, Verdict.Inconclusive)]
    public async Task GivenAResultPublicBeforeOrAfterAcceptance_WhenResolved_ThenOnlyAResultStillUnknownAtAcceptanceIsScored(int acceptedTicksAfterPublic, Verdict expected)
    {
        // Arrange: FY2026's result was announced on 10 February 2027.
        DateTimeOffset announced = Fixtures.Utc(2027, 2, 10, 12);
        FakeFundamentals fundamentals = new() { PublicAt = announced };
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2027, 3, 31), "revenue"));
        ClaimToResolve item = Fixtures.Item(claim, Fixtures.Ko, null) with { AcceptedAt = announced.AddTicks(acceptedTicksAfterPublic) };

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([item], AsOf, CancellationToken.None);

        // Assert: a known result is decided as inconclusive, which is final and official but never scored.
        ClaimResolution resolution = batch.Outcomes.ShouldHaveSingleItem().Resolution.ShouldNotBeNull();
        resolution.Verdict.ShouldBe(expected);
        resolution.Verification.Level.ShouldBe(VerificationLevel.Official);
    }

    [Fact]
    public async Task GivenAReleaseTheDayBeforeAcceptanceWhose8KIsListedDaysLater_WhenReadBeforeAndAfterIt_ThenItWaitsAndIsThenInconclusive()
    {
        // Arrange: FY2026's results were released on 19 February 2027; the thesis was accepted on 20 February at 10:00
        // UTC, the 10-K at 14:00; the 8-K furnishing the release is accepted on 23 February. Until then the source can
        // only date the result by its 10-K, after acceptance.
        FakeFundamentals fundamentals = new() { PublicAt = Fixtures.Utc(2027, 2, 20, 14) };
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2027, 2, 20), "revenue"));
        ClaimToResolve item = Fixtures.Item(claim, Fixtures.Ko, null) with { AcceptedAt = Fixtures.Utc(2027, 2, 20, 10) };

        // Act
        ResolutionBatch before = await Service(resolver).ResolveAsync([item], Fixtures.Utc(2027, 2, 21, 1), CancellationToken.None);
        fundamentals.PublicAt = Fixtures.Utc(2027, 2, 19, 5);
        ResolutionBatch after = await Service(resolver).ResolveAsync([item], Fixtures.Utc(2027, 2, 24, 1), CancellationToken.None);

        // Assert: pending (looked at again), never scored; then inconclusive as soon as the release is known.
        before.Outcomes.ShouldHaveSingleItem().Outcome.ShouldBe(ResolutionOutcome.NotYetAvailable);
        after.Outcomes.ShouldHaveSingleItem().Resolution.ShouldNotBeNull().Verdict.ShouldBe(Verdict.Inconclusive);
    }

    [Theory]
    [InlineData(-1, Verdict.Pending)]
    [InlineData(0, Verdict.Supported)]
    public async Task GivenNoReleaseBeforeAcceptance_WhenTheListingWaitEnds_ThenTheResultIsScoredFromThatDayOn(int ticksFromTheEndOfTheWait, Verdict expected)
    {
        // Arrange: accepted at 23:00 UTC on 20 February 2027, the 10-K the next day and no 8-K; the wait ends at 00:00
        // UTC on 6 March, counted from the acceptance day.
        FakeFundamentals fundamentals = new() { PublicAt = Fixtures.Utc(2027, 2, 21, 14) };
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2027, 2, 20), "revenue"));
        ClaimToResolve item = Fixtures.Item(claim, Fixtures.Ko, null) with { AcceptedAt = Fixtures.Utc(2027, 2, 20, 23) };
        DateTimeOffset waitEnds = Fixtures.Utc(2027, 3, 6);

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([item], waitEnds.AddTicks(ticksFromTheEndOfTheWait), CancellationToken.None);

        // Assert
        FundamentalsRule.ScoredFrom(item.AcceptedAt!.Value).ShouldBe(waitEnds);
        ClaimOutcome outcome = batch.Outcomes.ShouldHaveSingleItem();
        (outcome.Resolution?.Verdict ?? Verdict.Pending).ShouldBe(expected);
    }

    [Fact]
    public async Task GivenAThesisAcceptedLongBeforeIts10K_WhenTheClaimIsDue_ThenItIsScoredWithNoAddedWait()
    {
        // Arrange: accepted in June 2026; FY2026's 10-K is accepted on 20 February 2027; the claim is dated 31 March 2027.
        FakeFundamentals fundamentals = new() { PublicAt = Fixtures.Utc(2027, 2, 20, 14) };
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2027, 3, 31), "revenue"));
        ClaimToResolve item = Fixtures.Item(claim, Fixtures.Ko, null) with { AcceptedAt = Fixtures.Utc(2026, 6, 1) };

        // Act: the first run after the claim's date is over.
        ResolutionBatch batch = await Service(resolver).ResolveAsync([item], Fixtures.Utc(2027, 4, 1, 1), CancellationToken.None);

        // Assert
        batch.Outcomes.ShouldHaveSingleItem().Resolution.ShouldNotBeNull().Verdict.ShouldBe(Verdict.Supported);
    }

    [Fact]
    public async Task GivenAResultWhosePublicDateIsUnknown_WhenTheThesisWasAcceptedAfterTheYearEnded_ThenItIsNotScored()
    {
        // Arrange: the source cannot say when FY2026's result was public, so it counts as public from 31 December 2026.
        FakeFundamentals fundamentals = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2027, 3, 31), "revenue"));
        ClaimToResolve before = Fixtures.Item(claim, Fixtures.Ko, null) with { AcceptedAt = Fixtures.Utc(2026, 12, 30, 23) };
        ClaimToResolve after = Fixtures.Item(claim, Fixtures.Ko, null) with { AcceptedAt = Fixtures.Utc(2027, 1, 15) };

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([before, after], AsOf, CancellationToken.None);

        // Assert
        batch.Outcomes.Select(o => o.Resolution!.Verdict).ShouldBe([Verdict.Supported, Verdict.Inconclusive]);
    }

    [Fact]
    public async Task GivenAFundamentalsClaimWithoutItsAcceptanceTime_WhenResolved_ThenItStaysPending()
    {
        // Arrange
        FakeFundamentals fundamentals = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2026, 12, 31), "revenue"));

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([Fixtures.Item(claim, Fixtures.Ko, null) with { AcceptedAt = null }], AsOf, CancellationToken.None);

        // Assert
        batch.Outcomes.ShouldHaveSingleItem().Outcome.ShouldBe(ResolutionOutcome.NotYetAvailable);
    }

    [Fact]
    public async Task GivenAFundamentalsSourceThatDoesNotCoverTheCompany_WhenResolved_ThenTheClaimIsUnavailable()
    {
        // Arrange
        FakeFundamentals fundamentals = new() { Covered = false };
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2026, 12, 31), "revenue"));

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([Fixtures.Item(claim, Fixtures.Ko, null)], AsOf, CancellationToken.None);

        // Assert
        batch.Outcomes.ShouldHaveSingleItem().Outcome.ShouldBe(ResolutionOutcome.Unavailable);
    }

    [Fact]
    public async Task GivenAFundamentalsYearNotYetReported_WhenResolved_ThenTheClaimIsNotYetAvailable()
    {
        // Arrange: the watermark stops before the deadline, as when the fiscal year's 10-K is not filed yet.
        FakeFundamentals fundamentals = new() { CompleteThrough = Fixtures.Utc(2026, 6, 1) };
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null, fundamentals);
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2026, 12, 31), "revenue"));

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([Fixtures.Item(claim, Fixtures.Ko, null)], AsOf, CancellationToken.None);

        // Assert
        ClaimOutcome outcome = batch.Outcomes.ShouldHaveSingleItem();
        outcome.Outcome.ShouldBe(ResolutionOutcome.NotYetAvailable);
        outcome.Resolution.ShouldBeNull();
    }

    [Fact]
    public async Task GivenADisabledSource_WhenResolved_ThenItsClaimsAreUnavailableAndNothingIsFetched()
    {
        // Arrange
        CountingSource source = new(enabled: false);
        FakeFundamentals fundamentals = new() { Enabled = false };
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source, fundamentals);
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        ClaimToResolve[] claims =
        [
            Fixtures.Item(Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 105, ClaimTest.Touch, Fixtures.Utc(2026, 3, 20, 20)), Fixtures.Ko, entry),
            Fixtures.Item(Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2026, 12, 31), "revenue")), Fixtures.Ko, null),
        ];

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync(claims, AsOf, CancellationToken.None);

        // Assert
        batch.Outcomes.Select(o => o.Outcome).ShouldBe([ResolutionOutcome.Unavailable, ResolutionOutcome.Unavailable]);
        source.CloseCalls.ShouldBe(0);
        fundamentals.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task GivenAMarketWithNoPriceSource_WhenAPriceClaimIsResolved_ThenItIsUnavailable()
    {
        // Arrange
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, priceSource: null);
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 105, ClaimTest.Touch, Fixtures.Utc(2026, 3, 20, 20));

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync([Fixtures.Item(claim, Fixtures.Ko, null)], AsOf, CancellationToken.None);

        // Assert
        batch.Outcomes.ShouldHaveSingleItem().Outcome.ShouldBe(ResolutionOutcome.Unavailable);
    }

    [Fact]
    public async Task GivenAPriceClaimWithoutAnEntryOrWithDataShortOfTheDeadline_WhenResolved_ThenItIsNotYetAvailable()
    {
        // Arrange
        CountingSource source = new();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
        source.Set(Fixtures.Ko, Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), _ => 100), Fixtures.Utc(2026, 3, 13, 20));
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        Claim later = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 105, ClaimTest.At, Fixtures.Utc(2026, 3, 20, 20));

        // Act
        ResolutionBatch batch = await Service(resolver).ResolveAsync(
            [Fixtures.Item(later, Fixtures.Ko, entry: null), Fixtures.Item(later, Fixtures.Ko, entry)], AsOf, CancellationToken.None);

        // Assert
        batch.Outcomes.Select(o => o.Outcome).ShouldBe([ResolutionOutcome.NotYetAvailable, ResolutionOutcome.NotYetAvailable]);
        batch.Outcomes[0].Reason!.ShouldContain("entry");
    }

    [Fact]
    public async Task GivenAMarketWithoutAResolver_WhenResolved_ThenItsClaimsAreUnavailableAndOthersStillResolve()
    {
        // Arrange
        CountingSource source = new();
        CryptoSpotResolver crypto = new(source);
        source.Set(Fixtures.Eth, Fixtures.SessionCloses(crypto.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 12), _ => 2000), Fixtures.Utc(2026, 3, 12));
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9), Fixtures.P(2000));
        Claim orphan = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, Fixtures.Utc(2026, 3, 12));
        Claim ok = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Ge, 2000, ClaimTest.At, Fixtures.Utc(2026, 3, 12));

        // Act
        ResolutionBatch batch = await Service(crypto).ResolveAsync(
            [Fixtures.Item(orphan, Fixtures.Ko, entry), Fixtures.Item(ok, Fixtures.Eth, entry)], AsOf, CancellationToken.None);

        // Assert
        batch.Failures.ShouldBeEmpty();
        batch.Outcomes.Single(o => o.ClaimId == orphan.Id).Outcome.ShouldBe(ResolutionOutcome.Unavailable);
        batch.Outcomes.Single(o => o.ClaimId == ok.Id).Resolution!.Verdict.ShouldBe(Verdict.Supported);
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
        ResolutionBatch batch = await Service(resolver).ResolveAsync(
            [Fixtures.Item(outOfCoverage, Fixtures.Ko, entry), Fixtures.Item(misMapped, Fixtures.Ko, entry), Fixtures.Item(fine, Fixtures.Ko, entry)],
            AsOf,
            CancellationToken.None);

        // Assert
        batch.Failures.Select(f => f.ClaimId).ShouldBe([outOfCoverage.Id, misMapped.Id]);
        batch.Outcomes.ShouldHaveSingleItem().Resolution!.Verdict.ShouldBe(Verdict.Supported);
    }

    private static ClaimResolutionService Service(params IMarketResolver[] resolvers) => new(new MarketRegistry(resolvers));

    private sealed class CountingSource(bool enabled = true) : IPriceSource
    {
        private readonly InMemoryPriceSource _inner = new("counting", PriceLicence.Full);

        public int CloseCalls { get; private set; }

        public int WatermarkCalls { get; private set; }

        public DataSource Source => _inner.Source;

        public PriceLicence Licence => _inner.Licence;

        public bool Enabled => enabled;

        public bool Covers(InstrumentRef instrument) => true;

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

        public List<DateOnly> Deadlines { get; } = [];

        public bool Covered { get; init; } = true;

        public DateTimeOffset CompleteThrough { get; init; } = Fixtures.Utc(2027, 6, 1);

        public DateTimeOffset? PublicAt { get; set; }

        public DataSource Source { get; } = new("fake-fundamentals", "Fake", "Source: fake.");

        public bool Enabled { get; init; } = true;

        public bool Supports(string metric) => metric == "revenue";

        public Task<string?> IdentifyAsync(InstrumentRef instrument, DateTimeOffset notBefore, CancellationToken cancellationToken) => Task.FromResult<string?>(Fixtures.Issuer);

        public Task<FundamentalsReading?> ReadAsync(string issuer, string metric, DateOnly deadline, CancellationToken cancellationToken)
        {
            issuer.ShouldBe(Fixtures.Issuer);
            Calls++;
            Deadlines.Add(deadline);
            FundamentalsPoint point = new(new DateOnly(2026, 12, 31), MetricValue.FromDecimal(1200), "filing 0001 FY2026", PublicAt);
            return Task.FromResult(Covered ? new FundamentalsReading(point, CompleteThrough) : null);
        }
    }
}
