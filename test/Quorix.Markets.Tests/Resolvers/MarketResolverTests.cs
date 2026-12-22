// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Markets.Tests.Resolvers;

public sealed class MarketResolverTests
{
    private static readonly DateTimeOffset AsOf = Fixtures.Utc(2030, 1, 1);

    private static InMemoryPriceSource Source(PriceLicence? licence = null) => new("fixture", licence ?? PriceLicence.Full);

    private static InMemoryPriceSource HaltReportingSource() => new("fixture", PriceLicence.Full, confirmsHalts: true);

    // The ECB fixing on a day: 14:10 Frankfurt time.
    private static DateTimeOffset Fixing(EcbFxResolver resolver, int month, int day) => resolver.Calendar.SessionClose(new DateOnly(2026, month, day));

    [Theory]
    [InlineData(2026, 3, 7, 2026, 3, 6, 21)]   // Saturday -> Friday's close (EST)
    [InlineData(2026, 3, 8, 2026, 3, 6, 21)]   // Sunday (DST starts) -> Friday's close
    [InlineData(2026, 7, 3, 2026, 7, 2, 20)]   // Observed holiday -> Thursday's close (EDT)
    [InlineData(2026, 11, 27, 2026, 11, 27, 18)] // Early-close day -> 13:00 EST
    [InlineData(2026, 3, 9, 2026, 3, 9, 20)]   // Plain Monday -> 16:00 EDT
    public void GivenAnEquityBy_WhenTheDeadlineIsMapped_ThenItIsTheCloseOfTheLastSessionOnOrBefore(int y, int m, int d, int ey, int em, int ed, int eh)
    {
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());

        resolver.DeadlineFor(new DateOnly(y, m, d)).ShouldBe(Fixtures.Utc(ey, em, ed, eh));
    }

    [Fact]
    public void GivenAMappedDeadline_WhenItIsValidated_ThenItIsReturnedUnchanged()
    {
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        DateTimeOffset deadline = resolver.DeadlineFor(new DateOnly(2026, 7, 5));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, deadline);

        resolver.DeadlineOf(claim).ShouldBe(deadline);
    }

    [Theory]
    [InlineData(2026, 3, 9, 12)]  // mid-session, not a close
    [InlineData(2026, 3, 7, 21)]  // a Saturday
    [InlineData(2026, 3, 9, 21)]  // an hour after the EDT close (the EST close time)
    public void GivenAByThatIsNotASessionClose_WhenTheDeadlineIsValidated_ThenItIsRejectedWithAPlainMessage(int y, int m, int d, int h)
    {
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, Fixtures.Utc(y, m, d, h));

        Should.Throw<ArgumentException>(() => resolver.DeadlineOf(claim)).Message.ShouldContain("not a session close");
    }

    [Fact]
    public void GivenADateOutsideTheCalendar_WhenCoverageIsAsked_ThenTheResolverSaysNo()
    {
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());

        resolver.CoversDate(new DateOnly(2027, 6, 1)).ShouldBeTrue();
        resolver.CoversDate(new DateOnly(2029, 6, 1)).ShouldBeFalse();
        resolver.CoversDate(new DateOnly(2026, 1, 1)).ShouldBeFalse(); // the prior session is 2025-12-31
        new CryptoSpotResolver(Source()).CoversDate(new DateOnly(2040, 1, 1)).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAThirtyDayHaltTheSourceConfirms_WhenTheEntryIsStamped_ThenTheFirstCloseAfterTheHaltIsStamped()
    {
        // Arrange: no closes for 30 days after acceptance; the watermark is past the halt, which the source reports.
        InMemoryPriceSource source = HaltReportingSource();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
        source.Set(Fixtures.Ko, [new PriceObservation(Fixtures.Utc(2026, 4, 13, 20), Fixtures.P(51))], Fixtures.Utc(2026, 5, 1, 20));

        // Act
        PriceObservation? entry = await resolver.StampEntryAsync(Fixtures.Ko, Fixtures.Utc(2026, 3, 6, 22), CancellationToken.None);

        // Assert
        entry.ShouldNotBeNull().At.ShouldBe(Fixtures.Utc(2026, 4, 13, 20));
    }

    [Fact]
    public void GivenExtremePrices_WhenReturnAndExcessReturnClaimsAreJudged_ThenNothingOverflows()
    {
        // Arrange: entry of one micro-unit and a close at the top of the range.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        DateTimeOffset entryAt = Fixtures.Utc(2026, 3, 9, 20);
        DateTimeOffset deadline = Fixtures.Utc(2026, 3, 10, 20);
        PriceObservation entry = new(entryAt, new Quorix.Domain.Units.Price(1));
        PriceSeries huge = new([entry, new PriceObservation(deadline, new Quorix.Domain.Units.Price(long.MaxValue))], deadline);
        PriceSeries flat = new([new PriceObservation(entryAt, Fixtures.P(1)), new PriceObservation(deadline, new Quorix.Domain.Units.Price(1))], deadline);
        Claim excess = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Gt, 1000, ClaimTest.At, deadline);
        Claim plain = Fixtures.MakeClaim(ClaimMetrics.Return, ComparisonOp.Gt, 1000, ClaimTest.At, deadline);

        // Act
        ClaimResolution viaExcess = resolver.Resolve(Fixtures.Item(excess, Fixtures.Ko, entry), new ResolutionData(huge, flat, null), AsOf);
        ClaimResolution viaPlain = resolver.Resolve(Fixtures.Item(plain, Fixtures.Ko, entry), new ResolutionData(huge, null, null), AsOf);

        // Assert
        viaExcess.Verdict.ShouldBe(Verdict.Supported);
        viaPlain.Verdict.ShouldBe(Verdict.Supported);
    }

    [Fact]
    public void GivenBothReturnsBeyondTheLongRange_WhenAnExcessReturnClaimIsJudged_ThenTheDifferenceIsTakenBeforeClamping()
    {
        // Arrange: both entries are one micro-unit; the instrument doubles the benchmark's huge close, so each
        // return alone exceeds long.MaxValue micro-units but the excess is still clearly positive.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        DateTimeOffset entryAt = Fixtures.Utc(2026, 3, 9, 20);
        DateTimeOffset deadline = Fixtures.Utc(2026, 3, 10, 20);
        PriceObservation entry = new(entryAt, new Quorix.Domain.Units.Price(1));
        PriceSeries prices = new([entry, new PriceObservation(deadline, new Quorix.Domain.Units.Price(20_000_000_000_000))], deadline);
        PriceSeries benchmark = new([new PriceObservation(entryAt, new Quorix.Domain.Units.Price(1)), new PriceObservation(deadline, new Quorix.Domain.Units.Price(10_000_000_000_000))], deadline);
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Gt, 0, ClaimTest.At, deadline);

        // Act
        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(prices, benchmark, null), AsOf);

        // Assert
        resolution.Verdict.ShouldBe(Verdict.Supported);
    }

    [Fact]
    public void GivenAStoredTouchFundamentalsClaim_WhenItIsResolved_ThenItIsLeftUnverifiedWhileTheAtClaimIsJudged()
    {
        // Arrange: a fundamentals claim stored with test touch (refused at publish now); the same claim with test at.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source(), new Fixtures.StubFundamentals());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        DateTimeOffset deadline = resolver.DeadlineFor(new DateOnly(2026, 12, 31), "revenue");
        Claim touch = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.Touch, deadline);
        Claim at = touch with { Test = ClaimTest.At };
        FundamentalsReading complete = new(new FundamentalsPoint(new DateOnly(2026, 12, 31), MetricValue.FromDecimal(1200)), deadline);

        // Act
        ClaimResolution touched = resolver.Resolve(Fixtures.Item(touch, Fixtures.Ko, entry), new ResolutionData(null, null, complete), AsOf);
        ClaimResolution judged = resolver.Resolve(Fixtures.Item(at, Fixtures.Ko, entry), new ResolutionData(null, null, complete), AsOf);

        // Assert: no source would judge it by another test, and no data is fetched for it.
        resolver.OfficialSourceFor(Fixtures.Ko, touch).ShouldBeNull();
        resolver.NeedsOf(touch).ShouldBe(ResolutionNeeds.None);
        touched.Verdict.ShouldBe(Verdict.Pending);
        touched.Verification.ShouldBe(ClaimVerification.Unverified);
        judged.Verdict.ShouldBe(Verdict.Supported);
    }

    [Fact]
    public void GivenACryptoBy_WhenTheDeadlineIsMapped_ThenItIsThatDatesMidnightUtcEvenOnAWeekend()
    {
        CryptoSpotResolver resolver = new(Source());

        // "By D" includes the whole of day D, so the deadline is the next mark.
        resolver.DeadlineFor(new DateOnly(2026, 12, 19)).ShouldBe(Fixtures.Utc(2026, 12, 20));
        resolver.Mode.ShouldBe(ResolutionMode.FixedUtc);
    }

    [Theory]
    [InlineData(2026, 3, 6, 20, 59, 2026, 3, 6, 21)]  // before Friday's close -> Friday's close
    [InlineData(2026, 3, 6, 21, 0, 2026, 3, 9, 20)]   // exactly at the close -> the next close, strictly after
    [InlineData(2026, 3, 7, 12, 0, 2026, 3, 9, 20)]   // weekend -> Monday
    public async Task GivenAnAcceptanceTime_WhenTheEntryIsStamped_ThenItIsTheFirstCloseStrictlyAfter(int y, int m, int d, int h, int min, int ey, int em, int ed, int eh)
    {
        // Arrange
        InMemoryPriceSource source = Source();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
        source.Set(Fixtures.Ko, Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 20), i => 50 + i), Fixtures.Utc(2026, 3, 20, 21));

        // Act
        PriceObservation? entry = await resolver.StampEntryAsync(Fixtures.Ko, Fixtures.Utc(y, m, d, h, min), CancellationToken.None);

        // Assert
        entry.ShouldNotBeNull().At.ShouldBe(Fixtures.Utc(ey, em, ed, eh));
    }

    [Fact]
    public async Task GivenTheWatermarkIsBeforeTheEntryClose_WhenTheEntryIsStamped_ThenNothingIsStampedYet()
    {
        InMemoryPriceSource source = Source();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
        source.Set(Fixtures.Ko, [], Fixtures.Utc(2026, 3, 6, 21));

        PriceObservation? entry = await resolver.StampEntryAsync(Fixtures.Ko, Fixtures.Utc(2026, 3, 6, 22), CancellationToken.None);

        entry.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAHaltTheSourceConfirmsOnTheMark_WhenTheEntryIsStamped_ThenTheNextCloseTheInstrumentHasIsUsed()
    {
        // Arrange: a halt on Monday 2026-03-09, reported by the source; the next close in the data is Tuesday's.
        InMemoryPriceSource source = HaltReportingSource();
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
        source.Set(Fixtures.Ko, [new PriceObservation(Fixtures.Utc(2026, 3, 10, 20), Fixtures.P(51))], Fixtures.Utc(2026, 3, 12, 20));

        // Act
        PriceObservation? entry = await resolver.StampEntryAsync(Fixtures.Ko, Fixtures.Utc(2026, 3, 6, 22), CancellationToken.None);

        // Assert
        entry.ShouldNotBeNull().At.ShouldBe(Fixtures.Utc(2026, 3, 10, 20));
    }

    [Fact]
    public async Task GivenAMarketWithoutALicensedSource_WhenClaimsAreHandled_ThenNothingIsScoredStampedOrDecided()
    {
        // Arrange
        foreach (IPriceSource? source in new IPriceSource?[] { null, Source(PriceLicence.None), Source(new PriceLicence(Display: true, Derived: false)) })
        {
            UsEquityResolver resolver = new(UsEquityResolver.Nyse, source);
            PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
            Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.Touch, Fixtures.Utc(2026, 3, 20, 20));
            PriceSeries prices = new([new PriceObservation(Fixtures.Utc(2026, 3, 10, 20), Fixtures.P(200))], Fixtures.Utc(2030, 1, 1));

            // Act
            ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(prices, null, null), AsOf);
            PriceObservation? stamped = await resolver.StampEntryAsync(Fixtures.Ko, Fixtures.Utc(2026, 3, 6), CancellationToken.None);

            // Assert
            resolver.IsScored.ShouldBeFalse();
            resolution.Verdict.ShouldBe(Verdict.Pending);
            stamped.ShouldBeNull();
            resolver.NeedsOf(claim).ShouldBe(ResolutionNeeds.None);
        }
    }

    [Fact]
    public void GivenATextClaim_WhenResolved_ThenItIsPendingForTheJury()
    {
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));

        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(Fixtures.TextClaim(Fixtures.Utc(2026, 3, 20, 20)), Fixtures.Ko, entry), ResolutionData.Empty, AsOf);

        resolution.Verdict.ShouldBe(Verdict.Pending);
    }

    [Fact]
    public void GivenAReturnClaimThatIsMet_WhenResolved_ThenItIsSupportedWithTheEntryAndObservedValue()
    {
        // Arrange: entry 100, close 110 on the 12th (return +10%), claim return > 5% by the 13th.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        PriceSeries prices = new(
            [entry, new PriceObservation(Fixtures.Utc(2026, 3, 12, 20), Fixtures.P(110))],
            Fixtures.Utc(2026, 3, 13, 20));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Return, ComparisonOp.Gt, 0.05m, ClaimTest.Touch, Fixtures.Utc(2026, 3, 13, 20));

        // Act
        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(prices, null, null), AsOf);

        // Assert
        resolution.Verdict.ShouldBe(Verdict.Supported);
        resolution.EntryReference.ShouldBe(Fixtures.P(100));
        resolution.Observed.ShouldBe(MetricValue.FromDecimal(0.1m));
        resolution.ResolvedAt.ShouldBe(AsOf);
    }

    [Fact]
    public void GivenAReturnMetOnlyExactly_WhenATouchIsJudged_ThenTheCloseThatMetItIsTheObservedValueNotTheLastClose()
    {
        // Arrange: entry 3, closes 4 then 3. (4 - 3) / 3 = 0.3333333... exceeds 0.333333, though its value truncated
        // to micro-units does not, and the final close's return is 0.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(3));
        DateTimeOffset deadline = Fixtures.Utc(2026, 3, 11, 20);
        PriceSeries prices = new([entry, new PriceObservation(Fixtures.Utc(2026, 3, 10, 20), Fixtures.P(4)), new PriceObservation(deadline, Fixtures.P(3))], deadline);
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Return, ComparisonOp.Gt, 0.333333m, ClaimTest.Touch, deadline);

        // Act
        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(prices, null, null), AsOf);

        // Assert
        resolution.Verdict.ShouldBe(Verdict.Supported);
        resolution.Observed.ShouldBe(MetricValue.FromDecimal(0.333333m));
        resolution.Verification.ObservedAt.ShouldBe(Fixtures.Utc(2026, 3, 10, 20));
    }

    [Fact]
    public void GivenAnExcessReturnThatMeetsTheTargetOnlyExactly_WhenItIsJudged_ThenItIsSupportedAsAPlainReturnWouldBe()
    {
        // Arrange: KO 3 to 4 (+0.3333333...), SPY flat: the excess exceeds 0.333333 exactly, not once truncated.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        DateTimeOffset entryAt = Fixtures.Utc(2026, 3, 9, 20);
        DateTimeOffset deadline = Fixtures.Utc(2026, 3, 10, 20);
        PriceObservation entry = new(entryAt, Fixtures.P(3));
        PriceSeries ko = new([entry, new PriceObservation(deadline, Fixtures.P(4))], deadline);
        PriceSeries spy = new([new PriceObservation(entryAt, Fixtures.P(500)), new PriceObservation(deadline, Fixtures.P(500))], deadline);
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Gt, 0.333333m, ClaimTest.At, deadline);

        // Act
        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(ko, spy, null), AsOf);

        // Assert
        resolution.Verdict.ShouldBe(Verdict.Supported);
        resolution.Observed.ShouldBe(MetricValue.FromDecimal(0.333333m));
    }

    [Fact]
    public void GivenTwoRepeatingReturns_WhenAnExcessReturnIsShown_ThenTheExactDifferenceIsTruncatedOnce()
    {
        // Arrange: KO 3 to 4 (+0.3333333...), SPY 6 to 7 (+0.1666666...): the excess is 0.1666666..., shown as 0.166666;
        // truncating each return first would show 0.333333 - 0.166666 = 0.166667.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        DateTimeOffset entryAt = Fixtures.Utc(2026, 3, 9, 20);
        DateTimeOffset deadline = Fixtures.Utc(2026, 3, 10, 20);
        PriceObservation entry = new(entryAt, Fixtures.P(3));
        PriceSeries ko = new([entry, new PriceObservation(deadline, Fixtures.P(4))], deadline);
        PriceSeries spy = new([new PriceObservation(entryAt, Fixtures.P(6)), new PriceObservation(deadline, Fixtures.P(7))], deadline);
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Gt, 0.166666m, ClaimTest.At, deadline);

        // Act
        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(ko, spy, null), AsOf);

        // Assert
        resolution.Verdict.ShouldBe(Verdict.Supported);
        resolution.Observed.ShouldBe(MetricValue.FromDecimal(0.166666m));
    }

    [Fact]
    public void GivenClosesBeforeTheEntry_WhenAPriceTouchIsJudged_ThenOnlyClosesFromTheEntryCount()
    {
        // Arrange: a pre-acceptance close of 200 must not satisfy "price > 150".
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        PriceSeries prices = new(
            [new PriceObservation(Fixtures.Utc(2026, 3, 6, 21), Fixtures.P(200)), .. Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), _ => 100)],
            Fixtures.Utc(2026, 3, 13, 20));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 150, ClaimTest.Touch, Fixtures.Utc(2026, 3, 13, 20));

        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(prices, null, null), AsOf);

        resolution.Verdict.ShouldBe(Verdict.Rejected);
    }

    [Fact]
    public void GivenAnExcessReturnClaim_WhenTheBenchmarkRoseLess_ThenTheExcessIsTheDifferenceOfReturns()
    {
        // Arrange: KO +10%, SPY +4% over the same window => excess +6%.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        DateTimeOffset entryAt = Fixtures.Utc(2026, 3, 9, 20);
        DateTimeOffset laterAt = Fixtures.Utc(2026, 3, 13, 20);
        PriceObservation entry = new(entryAt, Fixtures.P(100));
        PriceSeries ko = new(Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), i => i == 4 ? 110 : 100), laterAt);
        PriceSeries spy = new(Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), i => i == 4 ? 520 : 500), laterAt);

        Claim beats = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Ge, 0.06m, ClaimTest.At, laterAt);
        Claim beatsBigger = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Gt, 0.07m, ClaimTest.At, laterAt);

        // Act
        ClaimResolution met = resolver.Resolve(Fixtures.Item(beats, Fixtures.Ko, entry), new ResolutionData(ko, spy, null), AsOf);
        ClaimResolution missed = resolver.Resolve(Fixtures.Item(beatsBigger, Fixtures.Ko, entry), new ResolutionData(ko, spy, null), AsOf);

        // Assert
        met.Verdict.ShouldBe(Verdict.Supported);
        met.Observed.ShouldBe(MetricValue.FromDecimal(0.06m));
        missed.Verdict.ShouldBe(Verdict.Rejected);
        resolver.NeedsOf(beats).ShouldBe(ResolutionNeeds.Prices | ResolutionNeeds.Benchmark);
    }

    [Fact]
    public void GivenTheBenchmarkWatermarkLags_WhenAnExcessReturnClaimIsJudged_ThenTheEarlierWatermarkKeepsItPending()
    {
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        DateTimeOffset entryAt = Fixtures.Utc(2026, 3, 9, 20);
        DateTimeOffset deadline = Fixtures.Utc(2026, 3, 13, 20);
        PriceObservation entry = new(entryAt, Fixtures.P(100));
        PriceSeries ko = new([entry, new PriceObservation(deadline, Fixtures.P(110))], deadline);
        PriceSeries spy = new([new PriceObservation(entryAt, Fixtures.P(500))], entryAt);
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Gt, 0, ClaimTest.At, deadline);

        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(ko, spy, null), AsOf);

        resolution.Verdict.ShouldBe(Verdict.Pending);
    }

    [Fact]
    public void GivenNoBenchmark_WhenAnExcessReturnClaimIsResolved_ThenNoSourceCoversItAndItStaysPendingAndUnverified()
    {
        MarketResolver resolver = new("FUT", ResolutionMode.DailyClose, SessionCalendar.RoundTheClock(), Source(), FixedBenchmark.None, null);
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9), Fixtures.P(100));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Gt, 0, ClaimTest.At, Fixtures.Utc(2026, 3, 13));

        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, InstrumentRef.Create("FUT", "ES"), entry), ResolutionData.Empty, AsOf);

        resolution.Verdict.ShouldBe(Verdict.Pending);
        resolution.Verification.Level.ShouldBe(VerificationLevel.Unverified);
        resolver.OfficialSourceFor(InstrumentRef.Create("FUT", "ES"), ClaimMetrics.ExcessReturn).ShouldBeNull();
        resolver.SupportsMetric(InstrumentRef.Create("FUT", "ES"), ClaimMetrics.ExcessReturn).ShouldBeFalse();
    }

    [Theory]
    [InlineData(2026, 5, 31, 2026, 5, 29)] // a Sunday
    [InlineData(2026, 12, 25, 2026, 12, 24)] // Christmas, an NYSE holiday
    [InlineData(2026, 6, 30, 2026, 6, 30)] // a session day
    public void GivenAFundamentalsBy_WhenTheDeadlineIsMapped_ThenItIsTheEndOfThatCalendarDateNotASessionClose(int y, int m, int d, int sy, int sm, int sd)
    {
        // Arrange
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source(), new Fixtures.StubFundamentals());
        DateOnly by = new(y, m, d);

        // Act
        DateTimeOffset deadline = resolver.DeadlineFor(by, "revenue");
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, deadline);
        Claim price = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.At, resolver.DeadlineFor(by, ClaimMetrics.Price));

        // Assert: the fiscal cutoff is the date asked for; the session close stays the deadline of a price claim.
        deadline.ShouldBe(new DateTimeOffset(by.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        resolver.FiscalCutoffOf(claim).ShouldBe(by);
        resolver.DeadlineOf(claim).ShouldBe(deadline);
        resolver.Calendar.LocalDate(resolver.DeadlineOf(price)).ShouldBe(new DateOnly(sy, sm, sd));
        resolver.FiscalCutoffOf(price).ShouldBeNull();
        Should.Throw<ArgumentException>(() => resolver.DeadlineOf(claim with { By = price.By }));
    }

    [Fact]
    public void GivenAFundamentalsReadingCompleteThroughTheCutoffDay_WhenJudged_ThenItIsDecidedOnlyOnceThatDayIsOver()
    {
        // Arrange: a year ending Sunday 31 May; the data is complete through the end of that day, or one tick short.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source(), new Fixtures.StubFundamentals());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, resolver.DeadlineFor(new DateOnly(2026, 5, 31), "revenue"));
        FundamentalsPoint year = new(new DateOnly(2026, 5, 31), MetricValue.FromDecimal(1200));
        DateTimeOffset endOfDay = Fixtures.Utc(2026, 6, 1).AddTicks(-1);

        // Act
        ClaimResolution complete = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(null, null, new FundamentalsReading(year, endOfDay)), AsOf);
        ClaimResolution shortOfIt = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(null, null, new FundamentalsReading(year, endOfDay.AddTicks(-1))), AsOf);

        // Assert
        complete.Verdict.ShouldBe(Verdict.Supported);
        shortOfIt.Verdict.ShouldBe(Verdict.Pending);
    }

    [Fact]
    public void GivenAFundamentalsClaimWithNoSource_WhenResolved_ThenItIsPending()
    {
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, Fixtures.Utc(2027, 1, 1));

        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), ResolutionData.Empty, AsOf);

        resolution.Verdict.ShouldBe(Verdict.Pending);
        resolver.SupportsMetric(Fixtures.Ko, "revenue").ShouldBeFalse();
    }

    [Fact]
    public void GivenAFundamentalsReading_WhenAClaimIsJudged_ThenTheFiscalYearEndingByTheDeadlineDecides()
    {
        // Arrange
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source(), new Fixtures.StubFundamentals());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        DateTimeOffset deadline = resolver.DeadlineFor(new DateOnly(2026, 12, 31), "revenue");
        Claim claim = Fixtures.MakeClaim("revenue", ComparisonOp.Gt, 1000, ClaimTest.At, deadline);
        FundamentalsPoint latest = FundamentalsRule.LatestFiscalYearEndingBy(
            [new FundamentalsPoint(new DateOnly(2025, 12, 31), MetricValue.FromDecimal(900)), new FundamentalsPoint(new DateOnly(2026, 12, 31), MetricValue.FromDecimal(1200)), new FundamentalsPoint(new DateOnly(2027, 12, 31), MetricValue.FromDecimal(5))],
            new DateOnly(2026, 12, 31))!.Value;

        // Act
        ClaimResolution reported = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(null, null, new FundamentalsReading(latest, deadline)), AsOf);
        ClaimResolution notYet = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(null, null, new FundamentalsReading(null, deadline.AddDays(-30))), AsOf);
        ClaimResolution never = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(null, null, new FundamentalsReading(null, deadline)), AsOf);

        // Assert
        latest.FiscalYearEnd.ShouldBe(new DateOnly(2026, 12, 31));
        reported.Verdict.ShouldBe(Verdict.Supported);
        reported.Verification.Attribution.ShouldBe("stub-fundamentals");
        reported.Verification.SourceRef.ShouldBe("NYSE:KO revenue fiscal year ended 2026-12-31");
        notYet.Verdict.ShouldBe(Verdict.Pending);
        notYet.Verification.ShouldBe(ClaimVerification.Unverified);
        never.Verdict.ShouldBe(Verdict.Inconclusive);
        never.Verification.Level.ShouldBe(VerificationLevel.Official);
    }

    [Fact]
    public void GivenAClaimWithoutAStampedEntry_WhenResolved_ThenItIsPending()
    {
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        PriceSeries prices = new([new PriceObservation(Fixtures.Utc(2026, 3, 10, 20), Fixtures.P(200))], Fixtures.Utc(2030, 1, 1));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 1, ClaimTest.Touch, Fixtures.Utc(2026, 3, 20, 20));

        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry: null), new ResolutionData(prices, null, null), AsOf);

        resolution.Verdict.ShouldBe(Verdict.Pending);
    }

    [Fact]
    public void GivenASeriesMissingASessionTheWatermarkHasPassed_WhenAnAtClaimIsJudged_ThenItStaysPendingUntilTheGapIsFilled()
    {
        // Arrange: 11 March is missing although the source's watermark is past the 12 March deadline, so the last close
        // on record (10 March, 120) must not decide "price > 110 at 11 March".
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        PriceObservation[] all = Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), i => i == 2 ? 105 : 120);
        PriceSeries gappy = new([.. all.Where(c => c.At != Fixtures.Utc(2026, 3, 11, 20))], Fixtures.Utc(2026, 3, 13, 20));
        PriceSeries whole = new(all, Fixtures.Utc(2026, 3, 13, 20));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 110, ClaimTest.At, Fixtures.Utc(2026, 3, 11, 20));

        // Act
        ClaimResolution withGap = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(gappy, null, null), AsOf);
        ClaimResolution filled = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(whole, null, null), AsOf);

        // Assert
        withGap.Verdict.ShouldBe(Verdict.Pending);
        withGap.Verification.ShouldBe(ClaimVerification.Unverified);
        filled.Verdict.ShouldBe(Verdict.Rejected, "the 11 March close was 105");
    }

    [Fact]
    public void GivenABenchmarkMissingASession_WhenAnExcessReturnClaimIsJudged_ThenItStaysPending()
    {
        // Arrange
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, Source());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        PriceSeries ko = new(Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), _ => 110), Fixtures.Utc(2026, 3, 13, 20));
        PriceSeries spy = new([.. Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), _ => 500).Where(c => c.At != Fixtures.Utc(2026, 3, 12, 20))], Fixtures.Utc(2026, 3, 13, 20));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.ExcessReturn, ComparisonOp.Lt, 0, ClaimTest.At, Fixtures.Utc(2026, 3, 13, 20));

        // Act
        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(ko, spy, null), AsOf);

        // Assert
        resolution.Verdict.ShouldBe(Verdict.Pending);
    }

    [Fact]
    public async Task GivenNoCloseOnTheMarkFromASourceThatCannotConfirmAHalt_WhenTheEntryIsStamped_ThenNothingIsStampedUntilTheCloseAppears()
    {
        // Arrange: the ECB fixing of Monday 5 January is missing although 6 and 7 January are published.
        InMemoryPriceSource source = Source();
        EcbFxResolver resolver = new(source);
        InstrumentRef eurUsd = InstrumentRef.Create("ECB", "EUR-USD");
        DateTimeOffset acceptedAt = Fixing(resolver, 1, 2).AddHours(1);
        source.Set(eurUsd, [new(Fixing(resolver, 1, 2), Fixtures.P(1.17m)), new(Fixing(resolver, 1, 6), Fixtures.P(1.18m)), new(Fixing(resolver, 1, 7), Fixtures.P(1.19m))], Fixing(resolver, 1, 7));

        // Act
        PriceObservation? whileMissing = await resolver.StampEntryAsync(eurUsd, acceptedAt, CancellationToken.None);
        source.Set(eurUsd, [new(Fixing(resolver, 1, 2), Fixtures.P(1.17m)), new(Fixing(resolver, 1, 5), Fixtures.P(1.16m)), new(Fixing(resolver, 1, 6), Fixtures.P(1.18m)), new(Fixing(resolver, 1, 7), Fixtures.P(1.19m))], Fixing(resolver, 1, 7));
        PriceObservation? oncePublished = await resolver.StampEntryAsync(eurUsd, acceptedAt, CancellationToken.None);

        // Assert
        whileMissing.ShouldBeNull("a later fixing must not become the entry for good");
        oncePublished.ShouldBe(new PriceObservation(Fixing(resolver, 1, 5), Fixtures.P(1.16m)));
    }

    [Fact]
    public async Task GivenAnAcceptanceBeforeTargetHolidays_WhenTheEntryIsStamped_ThenTheNextFixingSessionIsTheEntry()
    {
        // Arrange: accepted after Thursday 2 April's fixing; Good Friday and Easter Monday have no fixing.
        InMemoryPriceSource source = Source();
        EcbFxResolver resolver = new(source);
        InstrumentRef eurUsd = InstrumentRef.Create("ECB", "EUR-USD");
        source.Set(eurUsd, [new(Fixing(resolver, 4, 2), Fixtures.P(1.10m)), new(Fixing(resolver, 4, 7), Fixtures.P(1.12m))], Fixing(resolver, 4, 7));

        // Act
        PriceObservation? entry = await resolver.StampEntryAsync(eurUsd, Fixing(resolver, 4, 2).AddHours(1), CancellationToken.None);

        // Assert
        entry.ShouldBe(new PriceObservation(Fixing(resolver, 4, 7), Fixtures.P(1.12m)));
        resolver.EntryMarkAfter(Fixing(resolver, 4, 2).AddHours(1)).ShouldBe(Fixing(resolver, 4, 7));
    }

    [Fact]
    public void GivenASourceThatConfirmsHalts_WhenASeriesHasAGap_ThenTheVerdictRestsOnTheClosesItHas()
    {
        // Arrange: the 11 March close is missing because the instrument was halted, as the source reports.
        UsEquityResolver resolver = new(UsEquityResolver.Nyse, HaltReportingSource());
        PriceObservation entry = new(Fixtures.Utc(2026, 3, 9, 20), Fixtures.P(100));
        PriceSeries halted = new([.. Fixtures.SessionCloses(resolver.Calendar, new DateOnly(2026, 3, 9), new DateOnly(2026, 3, 13), _ => 120).Where(c => c.At != Fixtures.Utc(2026, 3, 11, 20))], Fixtures.Utc(2026, 3, 13, 20));
        Claim claim = Fixtures.MakeClaim(ClaimMetrics.Price, ComparisonOp.Gt, 110, ClaimTest.At, Fixtures.Utc(2026, 3, 11, 20));

        // Act
        ClaimResolution resolution = resolver.Resolve(Fixtures.Item(claim, Fixtures.Ko, entry), new ResolutionData(halted, null, null), AsOf);

        // Assert
        resolution.Verdict.ShouldBe(Verdict.Supported, "the last close before the deadline during a halt is the 10 March close");
    }
}
