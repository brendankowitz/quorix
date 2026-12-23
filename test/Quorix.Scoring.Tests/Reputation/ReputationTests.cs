// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Resolution;
using Quorix.Scoring.Claims;
using Quorix.Scoring.Reputation;

namespace Quorix.Scoring.Tests.Reputation;

/// <summary>INV-8 and the reputation formula.</summary>
public sealed class ReputationTests
{
    [Fact]
    public void GivenAnyCount_WhenShrinkageIsComputed_ThenItIsInZeroToOneAndIncreasesWithCount()
    {
        Gen.Int[0, 1_000_000].Sample(n =>
        {
            // Act
            double factor = Shrinkage.Factor(n);

            // Assert
            factor.ShouldBeGreaterThanOrEqualTo(0);
            factor.ShouldBeLessThan(1);
            Shrinkage.Factor(n + 1).ShouldBeGreaterThan(factor);
        });
    }

    [Fact]
    public void GivenThirtyItems_WhenShrunk_ThenHalfTheValueRemains()
    {
        Shrinkage.Factor(0).ShouldBe(0);
        Shrinkage.Apply(10, 30).ShouldBe(5);
        Should.Throw<ArgumentOutOfRangeException>(() => Shrinkage.Factor(-1));
    }

    [Fact]
    public void GivenAnyWholeCount_WhenShrinkageIsComputed_ThenItIsTheCountOverTheCountPlusThirty() =>
        Gen.Int[0, 1_000_000].Sample(n => Shrinkage.Factor(n).ShouldBe(n / (n + 30.0), 1e-12));

    [Fact]
    public void GivenAFractionalSumOfWeights_WhenShrunk_ThenTheFractionCounts() =>
        new ComponentScore(1, 0.7).Shrunk.ShouldBe(0.7 / 30.7, 1e-12);

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.1)]
    public void GivenACountThatIsNegativeOrNotFinite_WhenShrinkageIsComputed_ThenItIsRefused(double count) =>
        Should.Throw<ArgumentOutOfRangeException>(() => Shrinkage.Factor(count));

    [Fact]
    public void GivenOfficialAndVerifiedClaims_WhenShrunk_ThenTheCountIsTheSumOfTheirWeights()
    {
        double n = (9 * ClaimScores.Weight(VerificationLevel.Official)) + (30 * ClaimScores.Weight(VerificationLevel.Verified)) + (100 * ClaimScores.Weight(VerificationLevel.Peer));

        new ComponentScore(10, n).Shrunk.ShouldBe(5, 1e-9);
    }

    [Fact]
    public void GivenAnyRetrospectiveRecord_WhenDisciplineIsComputed_ThenItIsBetween08And1AndRisesWithOnTimeFilings()
    {
        Gen.Int[0, 500].SelectMany(owed => Gen.Int[0, owed].Select(onTime => (owed, onTime))).Sample(t =>
        {
            // Act
            double d = RetrospectiveDiscipline.Multiplier(t.onTime, t.owed);

            // Assert
            d.ShouldBeInRange(0.8, 1.0);
            if (t.onTime < t.owed)
            {
                RetrospectiveDiscipline.Multiplier(t.onTime + 1, t.owed).ShouldBeGreaterThan(d);
            }
        });
    }

    [Fact]
    public void GivenNoRetrospectiveOwedOrNoneOnTime_WhenDisciplineIsComputed_ThenItIsTheCeilingOrTheFloor()
    {
        RetrospectiveDiscipline.Multiplier(0, 0).ShouldBe(1.0);
        RetrospectiveDiscipline.Multiplier(0, 10).ShouldBe(0.8);
        Should.Throw<ArgumentOutOfRangeException>(() => RetrospectiveDiscipline.Multiplier(3, 2));
    }

    [Fact]
    public void GivenComponents_WhenReputationIsComputed_ThenItFollowsTheWeightedFormula()
    {
        // Arrange: every component has value 1 and 30 items (shrunk to 0.5).
        ComponentScore c = new(1, 30);
        ReputationComponents components = new(c, c, c, c, c, c with { Value = 2 });

        // Act
        double r = ReputationFormula.Compute(components, discipline: 0.9);

        // Assert: 1000 × 0.9 × 0.5 × (0.35 + 0.15 + 0.15 + 0.15 + 0.10 + 0.10 × 2)
        r.ShouldBe(1000 * 0.9 * 0.5 * 1.1, 1e-9);
        Should.Throw<ArgumentOutOfRangeException>(() => ReputationFormula.Compute(components, 0.79));
        Should.Throw<ArgumentOutOfRangeException>(() => ReputationFormula.Compute(components, double.NaN));
    }

    [Fact]
    public void GivenValues_WhenZNormalised_ThenTheyHaveZeroMeanAndUnitDeviation()
    {
        Gen.Double[-1000, 1000].Array[2, 50].Where(a => a.Distinct().Count() > 1).Sample(values =>
        {
            // Act
            double[] z = Normalisation.ZScores(values);

            // Assert
            z.Average().ShouldBe(0, 1e-9);
            Math.Sqrt(z.Sum(v => v * v) / z.Length).ShouldBe(1, 1e-9);
        });
    }

    [Fact]
    public void GivenIdenticalValues_WhenZNormalised_ThenAllAreZero()
    {
        Normalisation.ZScores([3, 3, 3]).ShouldBe([0, 0, 0]);
        Normalisation.ZScores([0.1, 0.1, 0.1]).ShouldBe([0, 0, 0]);
        Normalisation.ZScores([7]).ShouldBe([0]);
    }

    [Fact]
    public void GivenAResult180DaysOld_WhenDecayed_ThenItWeighsHalf()
    {
        Decay.Weight(TimeSpan.FromDays(180)).ShouldBe(0.5, 1e-12);
        Decay.Weight(TimeSpan.FromDays(360)).ShouldBe(0.25, 1e-12);
        Decay.Weight(TimeSpan.FromDays(-1)).ShouldBe(1);
    }

    [Fact]
    public void GivenTwentyNineOrThirtyResolvedClaims_WhenEligibilityIsChecked_ThenThirtyIsTheBar()
    {
        Leaderboard.IsEligible(29).ShouldBeFalse();
        Leaderboard.IsEligible(30).ShouldBeTrue();
    }
}
