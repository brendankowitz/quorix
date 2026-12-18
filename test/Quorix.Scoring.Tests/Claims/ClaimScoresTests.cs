// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;
using Quorix.Scoring.Claims;

namespace Quorix.Scoring.Tests.Claims;

/// <summary>INV-7: per-claim log and Brier scores, unscored verdicts and trivial-claim weight.</summary>
public sealed class ClaimScoresTests
{
    private static readonly Gen<Probability> Probabilities = Gen.Int[0, Probability.MaxBasisPoints].Select(bp => new Probability(bp));

    [Fact]
    public void GivenAnyProbabilityAndOutcome_WhenScored_ThenLogIsFiniteAndAtMostZeroAndBrierIsInZeroToOne()
    {
        Gen.Select(Probabilities, Gen.Bool).Sample((p, outcome) =>
        {
            // Act
            double log = ClaimScores.Log(p, outcome);
            double brier = ClaimScores.Brier(p, outcome);

            // Assert
            double.IsFinite(log).ShouldBeTrue();
            log.ShouldBeLessThanOrEqualTo(0);
            log.ShouldBeGreaterThanOrEqualTo(Math.Log(0.001) - 1e-12);
            brier.ShouldBeInRange(0, 1);
        });
    }

    [Fact]
    public void GivenAProbabilityInsideTheClamp_WhenScored_ThenTheFormulasAreExact()
    {
        Gen.Select(Gen.Int[10, 9_990], Gen.Bool).Sample((bp, outcome) =>
        {
            // Arrange
            Probability p = new(bp);
            double q = bp / 10_000.0;

            // Act / Assert
            ClaimScores.Log(p, outcome).ShouldBe(Math.Log(outcome ? q : 1 - q), 1e-12);
            ClaimScores.Brier(p, outcome).ShouldBe(Math.Pow(q - (outcome ? 1 : 0), 2), 1e-12);
        });
    }

    [Fact]
    public void GivenAnyProbability_WhenWeighted_ThenTrivialClaimsCarryAtMostATenthAndOthersFullWeight()
    {
        Probabilities.Sample(p =>
        {
            // Act
            double weight = ClaimScores.Weight(p);

            // Assert
            bool trivial = p.ToDouble() is > 0.95 or < 0.05;
            if (trivial)
            {
                weight.ShouldBeLessThanOrEqualTo(0.1);
            }
            else
            {
                weight.ShouldBe(1.0);
            }
        });
    }

    [Theory]
    [InlineData(Verdict.Pending)]
    [InlineData(Verdict.Inconclusive)]
    public void GivenAnUnresolvedOrInconclusiveVerdict_WhenScored_ThenTheClaimIsNotScored(Verdict verdict)
    {
        ClaimScores.Score(Probability.FromDouble(0.6), verdict).ShouldBeNull();
    }

    [Fact]
    public void GivenASupportedClaimAt55Percent_WhenScored_ThenItCarriesLogBrierAndFullWeight()
    {
        // Act
        ClaimScore score = ClaimScores.Score(Probability.FromDouble(0.55), Verdict.Supported).ShouldNotBeNull();

        // Assert
        score.Log.ShouldBe(Math.Log(0.55), 1e-12);
        score.Brier.ShouldBe(0.2025, 1e-12);
        score.Weight.ShouldBe(1.0);
    }

    [Fact]
    public void GivenACertainClaimThatFails_WhenScored_ThenTheLogScoreIsBoundedByTheClamp()
    {
        ClaimScores.Log(new Probability(10_000), outcome: false).ShouldBe(Math.Log(0.001), 1e-12);
    }
}
