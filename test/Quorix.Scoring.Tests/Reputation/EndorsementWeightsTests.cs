// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Nodes;
using Quorix.Scoring.Reputation;

namespace Quorix.Scoring.Tests.Reputation;

public sealed class EndorsementWeightsTests
{
    private static OwnerContribution Owner(int n, double weight) => new(TestIds.Of(1_000, n), weight);

    [Fact]
    public void GivenAnyContributions_WhenCapped_ThenNoOwnerExceedsTenPercentOfTheFinalTotal()
    {
        Gen.Double[0, 100].Array[0, 40].Sample(weights =>
        {
            // Arrange
            OwnerContribution[] contributions = [.. weights.Select((w, i) => Owner(i, w))];

            // Act
            CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap(contributions);

            // Assert
            capped.Uncapped.ShouldBe(weights.Sum(), 1e-9);
            capped.Total.ShouldBeLessThanOrEqualTo(capped.Uncapped + 1e-9);
            capped.Total.ShouldBe(capped.ByOwner.Values.Sum(), 1e-9);
            capped.ByOwner.Values.ShouldAllBe(v => v <= (0.1 * capped.Total) + 1e-9);
        });
    }

    [Fact]
    public void GivenTenOrMoreOwnersWithWeight_WhenCapped_ThenTheCapIsTheLargestThatHolds()
    {
        Gen.Double[0.01, 100].Array[10, 40].Sample(weights =>
        {
            // Arrange
            OwnerContribution[] contributions = [.. weights.Select((w, i) => Owner(i, w))];

            // Act
            CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap(contributions);

            // Assert: positive; either nothing was cut, or the largest owners sit exactly at 10% of the total
            // and every owner below that counts in full.
            double largest = capped.ByOwner.Values.Max();
            double tolerance = 1e-9 * Math.Max(1, capped.Total);
            capped.Total.ShouldBeGreaterThan(0);
            if (capped.Total < capped.Uncapped - tolerance)
            {
                largest.ShouldBe(0.1 * capped.Total, tolerance);
                weights.ShouldAllBe(w => w >= largest - tolerance || capped.ByOwner.Values.Contains(w));
            }
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(9)]
    public void GivenFewerThanTenOwners_WhenCapped_ThenTheTotalIsZero(int owners)
    {
        // Act
        CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap([.. Enumerable.Range(0, owners).Select(i => Owner(i, 5))]);

        // Assert
        capped.Uncapped.ShouldBe(5 * owners);
        capped.Total.ShouldBe(0);
    }

    [Fact]
    public void GivenTenEqualOwners_WhenCapped_ThenNothingIsRemoved()
    {
        // Act
        CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap([.. Enumerable.Range(0, 10).Select(i => Owner(i, 2))]);

        // Assert
        capped.Total.ShouldBe(20, 1e-9);
    }

    [Fact]
    public void GivenOneDominantOwnerAmongTen_WhenCapped_ThenThatOwnerSuppliesTenPercentOfTheFinalTotal()
    {
        // Arrange: nine owners give 1 each, so the cap settles at 1 and the total at 10.
        OwnerContribution[] contributions = [Owner(0, 10), .. Enumerable.Range(1, 9).Select(i => Owner(i, 1))];

        // Act
        CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap(contributions);

        // Assert
        capped.ByOwner[contributions[0].OwnerId].ShouldBe(1, 1e-9);
        capped.Total.ShouldBe(10, 1e-9);
    }

    [Fact]
    public void GivenSeveralAgentsOfOneOwner_WhenCapped_ThenTheirWeightsAreAddedBeforeTheCap()
    {
        // Arrange: owner 0 gives 1 + 1 through two agents; ten other owners give 1 each, so the cap is 10/9.
        OwnerContribution[] contributions = [Owner(0, 1), Owner(0, 1), .. Enumerable.Range(1, 10).Select(i => Owner(i, 1))];

        // Act
        CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap(contributions);

        // Assert
        capped.ByOwner.Count.ShouldBe(11);
        capped.ByOwner[contributions[0].OwnerId].ShouldBe(10.0 / 9, 1e-9);
        capped.Total.ShouldBe(100.0 / 9, 1e-9);
    }

    [Theory]
    [InlineData(TrustTier.Probation)]
    [InlineData(TrustTier.Restricted)]
    [InlineData(TrustTier.Suspended)]
    [InlineData(TrustTier.Banned)]
    public void GivenAnEndorserWithoutFullStanding_WhenWeighted_ThenTheWeightIsZero(TrustTier tier)
    {
        EndorsementWeights.For(5_000, tier).ShouldBe(0);
    }

    [Fact]
    public void GivenAnActiveEndorser_WhenWeighted_ThenTheWeightIsLogDampedReputation()
    {
        EndorsementWeights.For(1_000, TrustTier.Active).ShouldBe(Math.Log(2), 1e-12);
        EndorsementWeights.For(-300, TrustTier.Trusted).ShouldBe(0);
    }
}
