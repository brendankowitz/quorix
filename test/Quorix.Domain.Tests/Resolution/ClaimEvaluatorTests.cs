// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Domain.Tests.Resolution;

/// <summary>INV-4: touch and at resolution rules and the four verdicts.</summary>
public sealed class ClaimEvaluatorTests
{
    private static readonly DateTimeOffset Deadline = new(2027, 12, 18, 21, 0, 0, TimeSpan.Zero);
    private static readonly MetricValue Target = new(100);

    private static readonly Gen<MetricObservation> Observation =
        Gen.Select(Gen.Int[-60, 20], Gen.Long[90, 110], (day, value) => new MetricObservation(Deadline.AddDays(day), new MetricValue(value)));

    private static readonly Gen<ClaimCondition> Condition =
        Gen.Select(Gen.Enum<ComparisonOp>(), Gen.Enum<ClaimTest>(), (op, test) => new ClaimCondition(op, Target, test, Deadline));

    private static readonly Gen<DateTimeOffset> AsOf = Gen.Int[-60, 30].Select(day => Deadline.AddDays(day));

    [Fact]
    public void GivenASupportedTouchClaim_WhenMoreObservationsArriveLater_ThenItStaysSupported()
    {
        Gen.Select(Observation.Array[0, 20], Observation.Array[0, 20], AsOf, Gen.Int[0, 40], Gen.Enum<ComparisonOp>())
            .Sample((seen, later, asOf, laterDays, op) =>
            {
                // Arrange
                ClaimCondition touch = new(op, Target, ClaimTest.Touch, Deadline);
                Verdict before = ClaimEvaluator.Evaluate(touch, seen, asOf);

                // Act
                Verdict after = ClaimEvaluator.Evaluate(touch, [.. seen, .. later], asOf.AddDays(laterDays));

                // Assert
                return before != Verdict.Supported || after == Verdict.Supported;
            });
    }

    [Fact]
    public void GivenTheDeadlineHasPassed_WhenAnAtClaimIsEvaluated_ThenItEqualsTheConditionOnTheLastCloseByTheDeadline()
    {
        Gen.Select(Observation.Array[1, 20], Gen.Enum<ComparisonOp>(), Gen.Int[0, 30]).Sample((observations, op, daysAfter) =>
        {
            // Arrange: distinct timestamps, at least one on or before the deadline.
            MetricObservation[] distinct = [.. observations.DistinctBy(o => o.At)];
            ClaimCondition at = new(op, Target, ClaimTest.At, Deadline);
            MetricObservation[] byDeadline = [.. distinct.Where(o => o.At <= Deadline)];

            // Act
            Verdict verdict = ClaimEvaluator.Evaluate(at, distinct, Deadline.AddDays(daysAfter));

            // Assert
            Verdict expected = byDeadline.Length == 0
                ? Verdict.Inconclusive
                : at.IsMetBy(byDeadline.MaxBy(o => o.At).Value) ? Verdict.Supported : Verdict.Rejected;
            verdict.ShouldBe(expected);
        });
    }

    [Fact]
    public void GivenTheDeadlineHasNotPassed_WhenNoKnownCloseMeetsTheClaim_ThenItIsPending()
    {
        Gen.Select(Condition, Observation.Array[0, 20], Gen.Int[-60, -1]).Sample((condition, observations, day) =>
        {
            // Arrange
            DateTimeOffset asOf = Deadline.AddDays(day);
            bool touched = observations.Any(o => o.At <= asOf && condition.IsMetBy(o.Value));

            // Act
            Verdict verdict = ClaimEvaluator.Evaluate(condition, observations, asOf);

            // Assert
            verdict.ShouldBe(condition.Test == ClaimTest.Touch && touched ? Verdict.Supported : Verdict.Pending);
        });
    }

    [Fact]
    public void GivenAnyClaimAndData_WhenEvaluated_ThenObservationsAfterTheDeadlineAndAfterAsOfAreIgnored()
    {
        Gen.Select(Condition, Observation.Array[0, 20], AsOf).Sample((condition, observations, asOf) =>
        {
            // Arrange
            MetricObservation[] known = [.. observations.Where(o => o.At <= Deadline && o.At <= asOf)];

            // Act / Assert
            ClaimEvaluator.Evaluate(condition, observations, asOf).ShouldBe(ClaimEvaluator.Evaluate(condition, known, asOf));
        });
    }

    [Theory]
    [InlineData(ClaimTest.Touch)]
    [InlineData(ClaimTest.At)]
    public void GivenNoDataByTheDeadline_WhenEvaluatedAfterIt_ThenTheClaimIsInconclusive(ClaimTest test)
    {
        // Arrange
        ClaimCondition condition = new(ComparisonOp.Ge, Target, test, Deadline);
        MetricObservation lateOnly = new(Deadline.AddDays(1), new MetricValue(500));

        // Act / Assert
        ClaimEvaluator.Evaluate(condition, [lateOnly], Deadline.AddDays(5)).ShouldBe(Verdict.Inconclusive);
    }

    [Fact]
    public void GivenATouchClaimMetBeforeTheDeadline_WhenEvaluatedEarly_ThenItIsSupportedAtOnce()
    {
        // Arrange
        Claim claim = Samples.PriceClaim() with { By = Deadline };
        PriceObservation close = new(Deadline.AddDays(-100), Price.FromDecimal(72.5m));

        // Act / Assert
        ClaimEvaluator.Evaluate(claim, entryReference: null, [close], Deadline.AddDays(-99)).ShouldBe(Verdict.Supported);
    }

    [Fact]
    public void GivenATouchClaimNeverMet_WhenEvaluatedAfterTheDeadline_ThenItIsRejected()
    {
        // Arrange
        Claim claim = Samples.PriceClaim() with { By = Deadline };
        PriceObservation close = new(Deadline.AddDays(-1), Price.FromDecimal(72.39m));

        // Act / Assert
        ClaimEvaluator.Evaluate(claim, entryReference: null, [close], Deadline).ShouldBe(Verdict.Rejected);
    }

    [Theory]
    [InlineData("115", ComparisonOp.Ge, Verdict.Supported)]
    [InlineData("114.999999", ComparisonOp.Ge, Verdict.Rejected)]
    [InlineData("115", ComparisonOp.Gt, Verdict.Rejected)]
    public void GivenAReturnClaim_WhenJudgedAtTheDeadline_ThenTheReturnIsComparedExactly(string close, ComparisonOp op, Verdict expected)
    {
        // Arrange: a 15% return target from an entry of 100.
        Claim claim = Samples.PriceClaim() with
        {
            Metric = ClaimMetrics.Return, Op = op, Target = MetricValue.FromDecimal(0.15m), Test = ClaimTest.At, By = Deadline,
        };
        PriceObservation last = new(Deadline, Price.FromDecimal(decimal.Parse(close, System.Globalization.CultureInfo.InvariantCulture)));

        // Act
        Verdict verdict = ClaimEvaluator.Evaluate(claim, Price.FromDecimal(100m), [last], Deadline);

        // Assert
        verdict.ShouldBe(expected);
    }

    [Fact]
    public void GivenAReturnClaimWithoutAnEntryPrice_WhenEvaluated_ThenItIsPendingThenInconclusive()
    {
        // Arrange
        Claim claim = Samples.PriceClaim() with { Metric = ClaimMetrics.Return, By = Deadline };
        PriceObservation close = new(Deadline.AddDays(-1), Price.FromDecimal(100m));

        // Act / Assert
        ClaimEvaluator.Evaluate(claim, null, [close], Deadline.AddDays(-1)).ShouldBe(Verdict.Pending);
        ClaimEvaluator.Evaluate(claim, null, [close], Deadline).ShouldBe(Verdict.Inconclusive);
    }

    [Fact]
    public void GivenATextClaim_WhenEvaluatedFromData_ThenItIsLeftPendingForTheJury()
    {
        // Arrange
        Claim claim = Samples.TextClaim() with { By = Deadline };

        // Act / Assert
        ClaimEvaluator.Evaluate(claim, Price.FromDecimal(1m), [], Deadline.AddYears(1)).ShouldBe(Verdict.Pending);
        ClaimEvaluator.Evaluate(claim, [], Deadline.AddYears(1)).ShouldBe(Verdict.Pending);
    }

    [Fact]
    public void GivenAFundamentalsClaim_WhenEvaluatedFromMetricValues_ThenTheLatestValueByTheDeadlineDecides()
    {
        // Arrange: nroe > 0.10 judged on the latest fiscal-year value.
        Claim claim = Samples.PriceClaim() with
        {
            Kind = ClaimKind.Signpost, Metric = "nroe", Op = ComparisonOp.Gt, Target = MetricValue.FromDecimal(0.10m), Test = ClaimTest.At, By = Deadline,
        };
        MetricObservation[] fiscalYears =
        [
            new(Deadline.AddYears(-1), MetricValue.FromDecimal(0.08m)),
            new(Deadline.AddMonths(-2), MetricValue.FromDecimal(0.12m)),
        ];

        // Act / Assert
        ClaimEvaluator.Evaluate(claim, fiscalYears, Deadline).ShouldBe(Verdict.Supported);
        Should.Throw<ArgumentException>(() => ClaimEvaluator.Evaluate(claim, null, [], Deadline));
    }
}
