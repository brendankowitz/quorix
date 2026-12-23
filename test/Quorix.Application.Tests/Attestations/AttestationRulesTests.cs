// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using CsCheck;
using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Attest;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Attestations;

/// <summary>Right or wrong against the official result (Amendment A1, section 4.4).</summary>
public sealed class AttestationRulesTests
{
    private static readonly DateTimeOffset By = TestHost.Start;

    [Theory]
    [InlineData("price", 200, 201, true)]
    [InlineData("price", 200, 201.000001, false)]
    [InlineData("return", 0.0001, 0.000101, true)]
    [InlineData("return", 0.0001, 0.000099, true)]
    [InlineData("return", 0.0001, 0.000102, false)]
    [InlineData("return", 0, 0.000001, true)]
    [InlineData("return", 0, 0.000002, false)]
    [InlineData("excess_return", -0.0001, -0.000101, true)]
    [InlineData("excess_return", -0.0001, -0.000102, false)]
    [InlineData("excess_return", -0.2, -0.201, true)]
    [InlineData("excess_return", -0.2, -0.2011, false)]
    [InlineData("revenue", 5_000, 5_005, true)]
    [InlineData("revenue", 5_000, 5_005.1, false)]
    [InlineData("revenue", 100, 101, true)]
    [InlineData("revenue", 100, 101.1, false)]
    [InlineData("eps_diluted", 1.2, 1.21, true)]
    [InlineData("eps_diluted", 1.2, 1.22, false)]
    [InlineData("eps_diluted", -0.05, -0.07, false)]
    [InlineData("gross_margin", 0.4, 0.9, false)]
    [InlineData("gross_margin", 0.4, 0.402, true)]
    [InlineData("eps_diluted", 50, 50.05, true)]
    [InlineData("eps_diluted", 50, 50.051, false)]
    public void GivenAReportedValue_WhenComparedWithTheOfficialOne_ThenItsMetricsToleranceDecides(string metric, double official, double reported, bool right) =>
        IsRight(metric, ClaimTest.At, Verdict.Supported, AttestationStance.Confirm, (decimal)official, (decimal)reported).ShouldBe(right);

    [Fact]
    public void GivenAStanceAgainstTheVerdict_WhenTheValueIsWithinTolerance_ThenItIsWrong() =>
        IsRight("price", ClaimTest.At, Verdict.Supported, AttestationStance.Dispute, 200, 200).ShouldBe(false);

    [Theory]
    [InlineData(0, 150, false)]
    [InlineData(0, 201, true)]
    [InlineData(0, 201.000001, false)]
    [InlineData(1, 150, true)]
    [InlineData(-1, 150, true)]
    public void GivenATouchClaim_WhenTheReportWasObservedWithTheOfficialValueOrAtAnotherTime_ThenOnlyTheFirstIsHeldToTheTolerance(int officialTicksLater, double reported, bool right) =>
        IsRight("price", ClaimTest.Touch, Verdict.Rejected, AttestationStance.Dispute, 200, (decimal)reported, officialTicksLater, range: Range(100, 300, By.AddDays(-1), By.AddDays(1))).ShouldBe(right);

    [Theory]
    [InlineData(Verdict.Pending)]
    [InlineData(Verdict.Inconclusive)]
    public void GivenNoDecidedVerdict_WhenScored_ThenItIsNeitherRightNorWrong(Verdict verdict) =>
        IsRight("price", ClaimTest.At, verdict, AttestationStance.Confirm, 200, 200).ShouldBeNull();

    // A return is reported to six decimals, cut off or rounded, and its verdict is exact.

    [Theory]
    [InlineData("return", ComparisonOp.Gt, 0.333333, 0.333333, true, true)]
    [InlineData("return", ComparisonOp.Gt, 0.333333, 0.333332, false, true)]
    [InlineData("return", ComparisonOp.Gt, 0.333333, 0.333334, true, false)]
    [InlineData("return", ComparisonOp.Le, 0.333333, 0.333333, true, true)]
    [InlineData("return", ComparisonOp.Ge, 0.333333, 0.333333, true, true)]
    [InlineData("return", ComparisonOp.Lt, 0.333333, 0.333333, true, true)]
    [InlineData("return", ComparisonOp.Eq, 0.333333, 0.333333, true, true)]
    [InlineData("return", ComparisonOp.Eq, 0.333333, 0.333334, false, true)]
    [InlineData("return", ComparisonOp.Lt, -0.333333, -0.333333, true, true)]
    [InlineData("return", ComparisonOp.Ge, -0.333333, -0.333333, true, true)]
    [InlineData("return", ComparisonOp.Gt, -0.333333, -0.333333, true, true)]
    [InlineData("return", ComparisonOp.Lt, -0.333333, -0.333332, false, true)]
    [InlineData("return", ComparisonOp.Gt, 0, 0, true, true)]
    [InlineData("return", ComparisonOp.Lt, 0, 0, true, true)]
    [InlineData("excess_return", ComparisonOp.Gt, 0.333333, 0.333333, true, true)]
    [InlineData("excess_return", ComparisonOp.Gt, 0.333333, 0.333332, false, true)]
    [InlineData("price", ComparisonOp.Gt, 70, 70, false, true)]
    [InlineData("price", ComparisonOp.Le, 70, 70, true, false)]
    [InlineData("revenue", ComparisonOp.Gt, 70, 70, false, true)]
    public void GivenAValueNextToTheTarget_WhenRead_ThenBothStancesFitOnlyWhereItsEncodingHidesTheSide(
        string metric, ComparisonOp op, double target, double value, bool confirms, bool disputes)
    {
        // Act
        bool confirmed = Reads(metric, op, ClaimTest.At, target, AttestationStance.Confirm, value, null);
        bool disputed = Reads(metric, op, ClaimTest.At, target, AttestationStance.Dispute, value, null);

        // Assert
        (confirmed, disputed).ShouldBe((confirms, disputes));
    }

    [Theory]
    [InlineData("return", ComparisonOp.Gt, 0.333333, 0.333333, 0.333333, 0.1, true, true)]
    [InlineData("return", ComparisonOp.Gt, 0.333333, 0.333332, 0.333332, 0.1, false, true)]
    [InlineData("return", ComparisonOp.Gt, 0.333333, 0.333334, 0.333334, 0.1, true, false)]
    [InlineData("return", ComparisonOp.Lt, -0.333333, -0.333333, 0.1, -0.333333, true, true)]
    [InlineData("return", ComparisonOp.Eq, 0.333333, 0.333333, 0.4, 0.333333, true, true)]
    [InlineData("return", ComparisonOp.Eq, 0.333333, 0.333333, 0.333333, 0.1, true, true)]
    [InlineData("return", ComparisonOp.Eq, -0.333333, -0.333333, -0.333333, -0.4, true, true)]
    [InlineData("return", ComparisonOp.Eq, 0.333333, 0.4, 0.5, 0.333334, false, true)]
    [InlineData("price", ComparisonOp.Gt, 70, 70, 70, 69, false, true)]
    [InlineData("price", ComparisonOp.Eq, 70, 69, 71, 69, false, false)]
    [InlineData("price", ComparisonOp.Eq, 70, 69, 69.5, 69, false, true)]
    [InlineData("price", ComparisonOp.Eq, 70, 71, 72, 70.5, false, true)]
    [InlineData("price", ComparisonOp.Eq, 70, 70, 71, 69, true, false)]
    public void GivenATouchRangeNextToTheTarget_WhenRead_ThenAStanceFitsOnlyWhenTheRangeCanShowIt(
        string metric, ComparisonOp op, double target, double value, double high, double low, bool confirms, bool disputes)
    {
        // Act
        bool confirmed = Reads(metric, op, ClaimTest.Touch, target, AttestationStance.Confirm, value, (high, low));
        bool disputed = Reads(metric, op, ClaimTest.Touch, target, AttestationStance.Dispute, value, (high, low));

        // Assert
        (confirmed, disputed).ShouldBe((confirms, disputes));
    }

    [Theory]
    [InlineData(3_000_000, 4_000_000, "0.333333", ComparisonOp.Gt)]
    [InlineData(3_000_000, 2_000_000, "-0.333333", ComparisonOp.Lt)]
    [InlineData(10_000_000, 13_333_329, "0.333333", ComparisonOp.Lt)]
    [InlineData(10_000_000, 6_666_671, "-0.333333", ComparisonOp.Gt)]
    public void GivenTheOfficialFigureOfAReturn_WhenItIsReportedCutOffOrRounded_ThenTheOfficialStanceIsAccepted(long entry, long close, string reported, ComparisonOp op)
    {
        // Arrange: the exact return is just beyond the target, which it reads as when cut off (the first two) or rounded.
        double target = double.Parse(reported, CultureInfo.InvariantCulture);
        Claim claim = Claimed("return", op, ClaimTest.At, target);

        // Act
        Verdict official = ClaimEvaluator.Evaluate(claim, new Price(entry), [new PriceObservation(By, new Price(close))], By);
        bool confirmed = Reads("return", op, ClaimTest.At, target, AttestationStance.Confirm, target, null);

        // Assert
        official.ShouldBe(Verdict.Supported);
        confirmed.ShouldBeTrue();
    }

    [Fact]
    public void GivenAnyClosesOfAReturnClaim_WhenTheyAreReportedCutOffOrRounded_ThenTheOfficialStanceIsAccepted() =>
        Gen.Select(Gen.Long[1, 2_000], Gen.Long[1, 4_000].Array[1, 4], Gen.Int[-1, 1], Gen.Enum<ComparisonOp>(), Gen.Enum<ClaimTest>(), Gen.Bool).Sample((entry, closes, offset, op, test, rounded) =>
        {
            // Arrange: a target on, or one step beside, the reported value of the last close.
            decimal[] reported = [.. closes.Select(c => (c - entry) * 1_000_000m / entry).Select(m => (rounded ? Math.Round(m, MidpointRounding.AwayFromZero) : decimal.Truncate(m)) / 1_000_000m)];
            Claim claim = Claimed("return", op, test, (double)(reported[^1] + (offset / 1_000_000m)));
            PriceObservation[] observed = [.. closes.Select((c, i) => new PriceObservation(By.AddDays(i + 1 - closes.Length), new Price(c)))];
            Verdict official = ClaimEvaluator.Evaluate(claim, new Price(entry), observed, By);
            bool touch = test == ClaimTest.Touch;

            // Act
            bool accepted = Reads(
                "return", op, test, (double)claim.Target!.Value.ToDecimal(), official == Verdict.Supported ? AttestationStance.Confirm : AttestationStance.Dispute, (double)reported[^1],
                touch ? ((double)reported.Max(), (double)reported.Min()) : null);

            // Assert: only an exact target inside the range of a touch cannot be settled by that range, either way.
            (accepted || (touch && op == ComparisonOp.Eq)).ShouldBeTrue();
        });

    [Theory]
    [InlineData("return", null, true)]
    [InlineData("return", "ratio", true)]
    [InlineData("return", "fraction", true)]
    [InlineData("return", "percent", false)]
    [InlineData("return", "USD", false)]
    [InlineData("excess_return", "ratio", true)]
    [InlineData("excess_return", "bps", false)]
    [InlineData("revenue", null, false)]
    [InlineData("revenue", "EUR", true)]
    [InlineData("revenue", "millions", false)]
    [InlineData("revenue", "USD", true, "USD")]
    [InlineData("revenue", "EUR", false, "USD")]
    [InlineData("revenue", null, false, "USD")]
    [InlineData("eps_diluted", "USD", true)]
    [InlineData("eps_diluted", "USD", true, "USD")]
    [InlineData("eps_diluted", "AUD", false, "USD")]
    [InlineData("eps_diluted", "percent", false)]
    [InlineData("gross_margin", "percent", true)]
    public void GivenAUnit_WhenTheMetricCannotHaveIt_ThenItIsRefusedAndTheAcceptedOnesAreNamed(string metric, string? unit, bool accepted, string? officialCurrency = null)
    {
        // Act
        QxResult<AttestedReport> read = Read(metric, ComparisonOp.Gt, ClaimTest.At, 0.2, AttestationStance.Confirm, 10, null, unit, officialCurrency);

        // Assert
        read.IsSuccess.ShouldBe(accepted);
        if (!accepted)
        {
            ValidationError error = read.Error!.Details.ShouldHaveSingleItem();
            error.Path.ShouldBe("unit");
            error.Message.ShouldContain(metric is "return" or "excess_return" ? "ratio or fraction" : "USD");
        }
    }

    [Theory]
    [InlineData("revenue", "sec-edgar", "USD", AttestationStance.Confirm, 5_000, true)]
    [InlineData("revenue", "sec-edgar", "EUR", AttestationStance.Confirm, 5_000, null)]
    [InlineData("eps_diluted", "sec-edgar", "EUR", AttestationStance.Confirm, 5_000, null)]
    [InlineData("revenue", "sec-edgar", "EUR", AttestationStance.Confirm, 9_000, null)]
    [InlineData("revenue", "sec-edgar", "EUR", AttestationStance.Dispute, 5_000, false)]
    [InlineData("revenue", "of-no-known-currency", "EUR", AttestationStance.Confirm, 5_000, true)]
    public void GivenAnAmountInACurrency_WhenTheOfficialSourceCountsInAnother_ThenTheirValuesAreNeverCompared(
        string metric, string source, string? unit, AttestationStance stance, double reported, bool? right) =>
        IsRight(metric, ClaimTest.At, Verdict.Supported, stance, 5_000, (decimal)reported, unit: unit, source: source).ShouldBe(right);

    [Theory]
    [InlineData("USD", "USD", AttestationStance.Confirm, 200, true)]
    [InlineData("USD", "USD", AttestationStance.Confirm, 300, false)]
    [InlineData("EUR", "USD", AttestationStance.Confirm, 200, null)]
    [InlineData("EUR", "USD", AttestationStance.Confirm, 300, null)]
    [InlineData("EUR", "USD", AttestationStance.Dispute, 200, false)]
    [InlineData("EUR", "", AttestationStance.Confirm, 200, true)]
    public void GivenAPriceInACurrency_WhenTheInstrumentIsQuotedInAnother_ThenTheirValuesAreNeverCompared(
        string unit, string quoteCurrency, AttestationStance stance, double reported, bool? right) =>
        IsRight("price", ClaimTest.At, Verdict.Supported, stance, 200, (decimal)reported, unit: unit, quoteCurrency: quoteCurrency).ShouldBe(right);

    [Theory]
    [InlineData("price", "USD", null)]
    [InlineData("return", null, null)]
    [InlineData("revenue", "USD", null)]
    [InlineData("price", null, 200)]
    [InlineData("revenue", null, 200)]
    public void GivenAReportThatLostItsValueOrItsCurrency_WhenScored_ThenItFailsInsteadOfBeingRight(string metric, string? unit, int? reported) =>
        Should.Throw<InvalidDataException>(() => IsRight(
            metric, ClaimTest.At, Verdict.Supported, AttestationStance.Confirm, 200, reported, unit: unit, source: "sec-edgar", quoteCurrency: "USD"));

    [Theory]
    [InlineData("price", "USD")]
    [InlineData("return", null)]
    public void GivenATouchReportOfAnotherMomentThatLostItsValue_WhenScored_ThenItFailsInsteadOfBeingRight(string metric, string? unit) =>
        Should.Throw<InvalidDataException>(() => IsRight(
            metric, ClaimTest.Touch, Verdict.Supported, AttestationStance.Confirm, 200, null, officialTicksLater: 1, unit: unit, quoteCurrency: "USD", range: Range(100, 300, By, By)));

    [Theory]
    [InlineData("price", Verdict.Rejected, AttestationStance.Dispute, 90, 60, 70, false)]
    [InlineData("price", Verdict.Rejected, AttestationStance.Dispute, 50, 60, 70, false)]
    [InlineData("price", Verdict.Rejected, AttestationStance.Dispute, 65, 60, 70, true)]
    [InlineData("price", Verdict.Rejected, AttestationStance.Dispute, 70.35, 60, 70, true)]
    [InlineData("price", Verdict.Rejected, AttestationStance.Dispute, 70.36, 60, 70, false)]
    [InlineData("price", Verdict.Rejected, AttestationStance.Dispute, 59.71, 60, 70, true)]
    [InlineData("price", Verdict.Rejected, AttestationStance.Dispute, 59.69, 60, 70, false)]
    [InlineData("price", Verdict.Supported, AttestationStance.Confirm, 90, 60, 70, false)]
    [InlineData("price", Verdict.Supported, AttestationStance.Confirm, 65, 60, 70, true)]
    [InlineData("return", Verdict.Rejected, AttestationStance.Dispute, 0.000001, -0.1, 0, true)]
    [InlineData("return", Verdict.Rejected, AttestationStance.Dispute, 0.000003, -0.1, 0, false)]
    public void GivenATouchReportOfAnotherMoment_WhenTheOfficialValueIsFromTheTimeOfItsRange_ThenTheRangeMustHoldIt(
        string metric, Verdict verdict, AttestationStance stance, double official, double low, double high, bool right) =>
        IsRight(metric, ClaimTest.Touch, verdict, stance, (decimal)official, (decimal)high, officialTicksLater: -1, range: Range(low, high, By.AddDays(-1), By)).ShouldBe(right);

    [Theory]
    [InlineData(-2, -1, true)]
    [InlineData(1, 2, true)]
    [InlineData(-2, 0, false)]
    [InlineData(0, 2, false)]
    public void GivenATouchReportThatTheOfficialValueContradicts_WhenItsRangeIsOfAnotherTime_ThenItsStanceAloneDecides(int fromTicks, int toTicks, bool right)
    {
        // The official value is from five ticks before the report, and the range starts and ends that many ticks from it.
        AttestedRange range = Range(60, 70, By.AddTicks(fromTicks - 5), By.AddTicks(toTicks - 5));
        IsRight("price", ClaimTest.Touch, Verdict.Rejected, AttestationStance.Dispute, 90, 65, officialTicksLater: -5, range: range).ShouldBe(right);
    }

    [Fact]
    public void GivenATouchReportThatLostItsRange_WhenScored_ThenItFailsInsteadOfBeingRight() =>
        Should.Throw<InvalidDataException>(() => IsRight("price", ClaimTest.Touch, Verdict.Supported, AttestationStance.Confirm, 200, 200, officialTicksLater: 1))
            .Message.ShouldContain("range");

    [Theory]
    [InlineData(ClaimTest.At, null, 0)]
    [InlineData(ClaimTest.At, 200, null)]
    [InlineData(ClaimTest.Touch, null, 1)]
    [InlineData(ClaimTest.Touch, 200, null)]
    public void GivenAnOfficialResultThatLostItsValueOrItsTime_WhenScored_ThenItFailsInsteadOfMakingTheReportRight(ClaimTest test, int? official, int? officialTicksLater) =>
        Should.Throw<InvalidDataException>(() => IsRight("price", test, Verdict.Supported, AttestationStance.Confirm, official, 200, officialTicksLater, range: Range(100, 300, By, By))).Message.ShouldContain("official");

    [Theory]
    [InlineData("price", null, 200, 200, 0, AttestationStance.Confirm)]
    [InlineData("revenue", null, 200, 200, 0, AttestationStance.Confirm)]
    [InlineData("price", null, 200, 200, 0, AttestationStance.Dispute)]
    [InlineData("return", null, null, 200, 0, AttestationStance.Dispute)]
    [InlineData("price", "USD", 200, null, 0, AttestationStance.Dispute)]
    [InlineData("price", "USD", 200, 200, null, AttestationStance.Dispute)]
    public void GivenADamagedReportOrResult_WhenItsStanceIsWrongOrTheCurrencyIsUnknown_ThenItStillFailsInsteadOfBeingScored(
        string metric, string? unit, int? reported, int? official, int? officialTicksLater, AttestationStance stance) =>
        Should.Throw<InvalidDataException>(() => IsRight(metric, ClaimTest.At, Verdict.Supported, stance, official, reported, officialTicksLater, unit));

    [Theory]
    [InlineData(AttestationStance.Confirm, true, true)]
    [InlineData(AttestationStance.Dispute, false, false)]
    public void GivenAnEvent_WhenScored_ThenItsReportNeedsNoValue(AttestationStance stance, bool occurred, bool right) =>
        IsRight(ClaimMetrics.Text, ClaimTest.At, Verdict.Supported, stance, 1, null, occurred: occurred).ShouldBe(right);

    [Theory]
    [InlineData(AttestationStance.Confirm, null)]
    [InlineData(AttestationStance.Dispute, null)]
    [InlineData(AttestationStance.Confirm, false)]
    [InlineData(AttestationStance.Dispute, true)]
    public void GivenAnEventReportWithoutItsAnswerOrWithTheOppositeOne_WhenScored_ThenItFails(AttestationStance stance, bool? occurred) =>
        Should.Throw<InvalidDataException>(() => IsRight(ClaimMetrics.Text, ClaimTest.At, Verdict.Supported, stance, 1, null, occurred: occurred));

    [Fact]
    public void GivenAReturn_WhenTheInstrumentHasAQuoteCurrency_ThenItIsStillCompared() =>
        IsRight("return", ClaimTest.At, Verdict.Supported, AttestationStance.Confirm, 5, 5, quoteCurrency: "USD").ShouldBe(true);

    private static bool Reads(string metric, ComparisonOp op, ClaimTest test, double target, AttestationStance stance, double value, (double High, double Low)? range)
    {
        QxResult<AttestedReport> read = Read(metric, op, test, target, stance, value, range, metric is "price" or "revenue" ? "USD" : null);
        read.Error?.Details.ShouldAllBe(d => d.Path == "stance" || d.Path == "range");
        return read.IsSuccess;
    }

    private static QxResult<AttestedReport> Read(
        string metric, ComparisonOp op, ClaimTest test, double target, AttestationStance stance, double value, (double High, double Low)? range, string? unit, string? officialCurrency = null)
    {
        Claim claim = Claimed(metric, op, test, target);
        DateTimeOffset published = By.AddDays(-10);
        Thesis thesis = new(
            TestHost.NewId(), 1, TestHost.NewId(), TestHost.NewId(), TestHost.Ko, new VersionRef(TestHost.NewId(), 1), ThesisAction.Buy, 10, 4, "Summary.", null, [claim], [],
            Context.Any, new Disclosures(false, "model", []), false, published, By, null);
        AttestationRangeInput? sent = range is { } r ? new(Text(r.High), Text(r.Low), published, By) : null;
        QxResult<AttestedReport> read = AttestationRules.Read(thesis, claim, new AttestationInput(stance, Text(value), By, unit, AttestationSourceKind.Other, "source", By, sent));
        return read.IsSuccess && AttestationRules.CurrencyRefusal(claim, read.Value, "USD", officialCurrency) is { } refusal ? QxResult.Failure<AttestedReport>(refusal) : read;
    }

    [Theory]
    [InlineData(ClaimMetrics.Return, long.MaxValue, AttestationStance.Confirm, null)]
    [InlineData(ClaimMetrics.ExcessReturn, long.MaxValue, AttestationStance.Confirm, null)]
    [InlineData(ClaimMetrics.ExcessReturn, long.MinValue, AttestationStance.Confirm, null)]
    [InlineData(ClaimMetrics.Return, long.MaxValue, AttestationStance.Dispute, false)]
    [InlineData(ClaimMetrics.Return, long.MaxValue - 1, AttestationStance.Confirm, true)]
    public void GivenAnOfficialReturnBeyondWhatIsStored_WhenAReportEqualsItsStandIn_ThenItIsNotRight(string metric, long micros, AttestationStance stance, bool? right)
    {
        decimal official = new MetricValue(micros).ToDecimal();

        IsRight(metric, ClaimTest.At, Verdict.Supported, stance, official, official, unit: null).ShouldBe(right);
    }

    private static AttestedRange Range(double low, double high, DateTimeOffset from, DateTimeOffset to) =>
        new(MetricValue.FromDecimal((decimal)high), MetricValue.FromDecimal((decimal)low), from, to);

    private static Claim Claimed(string metric, ComparisonOp op, ClaimTest test, double target) =>
        new(TestHost.NewId(), ClaimKind.Claim, metric, op, MetricValue.FromDecimal((decimal)target), test, By, new Probability(5_000), null);

    private static string Text(double value) => ((decimal)value).ToString(CultureInfo.InvariantCulture);

    private static bool? IsRight(string metric, ClaimTest test, Verdict verdict, AttestationStance stance, decimal? official, decimal? reported, int? officialTicksLater = 0, string? unit = "USD", string source = "test", string quoteCurrency = "", AttestedRange? range = null, bool? occurred = null)
    {
        Claim claim = new(TestHost.NewId(), ClaimKind.Claim, metric, ComparisonOp.Gt, MetricValue.FromDecimal(1m), test, By, new Probability(5_000), null);
        AttestedReport report = new(stance, reported is { } value ? MetricValue.FromDecimal(value) : null, occurred, By, unit, range, AttestationSourceKind.Other, "source", By);
        ClaimResolution resolution = new(claim.Id, new VersionRef(TestHost.NewId(), 1), verdict, By, null, official is { } observed ? MetricValue.FromDecimal(observed) : null, ClaimVerification.ByResolver(source, "reference", officialTicksLater is { } later ? By.AddTicks(later) : null));
        return AttestationRules.IsRight(report, claim, resolution, quoteCurrency, AttestationOptions.Default);
    }
}
