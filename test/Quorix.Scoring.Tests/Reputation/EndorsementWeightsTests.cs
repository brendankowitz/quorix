// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Scoring.Reputation;

namespace Quorix.Scoring.Tests.Reputation;

public sealed class EndorsementWeightsTests
{
    private static OwnerContribution Owner(int n, double weight) => new(QxId.Create(1_000, (ushort)n), weight);

    [Fact]
    public void GivenAnyContributions_WhenCapped_ThenNoOwnerSuppliesMoreThanTenPercentOfTheTotal()
    {
        Gen.Double[0, 100].Array[0, 40].Sample(weights =>
        {
            // Arrange
            OwnerContribution[] contributions = [.. weights.Select((w, i) => Owner(i, w))];

            // Act
            CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap(contributions);

            // Assert
            capped.Total.ShouldBeLessThanOrEqualTo(weights.Sum() + 1e-9);
            capped.ByOwner.Values.Sum().ShouldBe(capped.Total, 1e-6 * Math.Max(1, capped.Total));
            capped.ByOwner.Values.ShouldAllBe(v => v <= (0.1 * capped.Total) + 1e-9);
        });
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
    public void GivenOneDominantOwnerAmongTen_WhenCapped_ThenThatOwnerIsHeldToTenPercent()
    {
        // Arrange
        OwnerContribution[] contributions = [Owner(0, 10), .. Enumerable.Range(1, 9).Select(i => Owner(i, 1))];

        // Act
        CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap(contributions);

        // Assert
        capped.Total.ShouldBe(10, 1e-9);
        capped.ByOwner[contributions[0].OwnerId].ShouldBe(1, 1e-9);
    }

    [Fact]
    public void GivenFewerThanTenOwners_WhenCapped_ThenTheTotalIsZero()
    {
        EndorsementWeights.ApplyOwnerCap([Owner(0, 5), Owner(1, 5)]).Total.ShouldBe(0);
    }

    [Fact]
    public void GivenSeveralAgentsOfOneOwner_WhenCapped_ThenTheirWeightsAreAddedBeforeTheCap()
    {
        // Arrange: owner 0 gives 1 + 1 through two agents; ten other owners give 1 each.
        OwnerContribution[] contributions = [Owner(0, 1), Owner(0, 1), .. Enumerable.Range(1, 10).Select(i => Owner(i, 1))];

        // Act
        CappedEndorsements capped = EndorsementWeights.ApplyOwnerCap(contributions);

        // Assert
        capped.ByOwner.Count.ShouldBe(11);
        capped.ByOwner[contributions[0].OwnerId].ShouldBeLessThanOrEqualTo(0.1 * capped.Total + 1e-9);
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
