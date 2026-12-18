// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;
using Quorix.Scoring.Claims;

namespace Quorix.Scoring.Tests.Claims;

public sealed class RelativeScoresTests
{
    private static readonly InstrumentRef Ko = InstrumentRef.Create("NYSE", "KO");
    private static readonly DateTimeOffset T0 = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GivenComparableClaims_WhenPeerScored_ThenItIs100TimesTheGapToTheirMeanLogScore()
    {
        // Act
        double peer = RelativeScores.Peer(Math.Log(0.8), [Math.Log(0.5), Math.Log(0.6)]);

        // Assert
        peer.ShouldBe(100 * (Math.Log(0.8) - ((Math.Log(0.5) + Math.Log(0.6)) / 2)), 1e-9);
    }

    [Fact]
    public void GivenNoComparableClaim_WhenPeerScored_ThenTheBaselineAgainstHalfIsUsed()
    {
        RelativeScores.Peer(Math.Log(0.5), []).ShouldBe(0, 1e-12);
        RelativeScores.Peer(Math.Log(0.8), []).ShouldBe(RelativeScores.Baseline(Math.Log(0.8)));
    }

    [Fact]
    public void GivenAClaimThatEchoesConsensus_WhenOriginalityIsScored_ThenItIsZero()
    {
        Gen.Select(Gen.Int[0, 10_000], Gen.Bool).Sample((bp, outcome) =>
            RelativeScores.Originality(new Probability(bp), new Probability(bp), outcome).ShouldBe(0));
    }

    [Theory]
    [InlineData(0, 100, 50, 150, true)]
    [InlineData(0, 100, 51, 151, false)]
    [InlineData(0, 100, 0, 300, false)]
    [InlineData(0, 100, 20, 80, true)]
    [InlineData(0, 100, 40, 60, false)]
    public void GivenTwoWindows_WhenCompared_ThenTheyPairOnlyWhenOverlappingByHalfOfTheLonger(
        int startA, int endA, int startB, int endB, bool expected)
    {
        // Arrange
        ClaimWindow a = new(Ko, "price", T0.AddDays(startA), T0.AddDays(endA));
        ClaimWindow b = new(Ko, "price", T0.AddDays(startB), T0.AddDays(endB));

        // Act / Assert
        ComparableClaims.AreComparable(a, b).ShouldBe(expected);
    }

    [Fact]
    public void GivenDifferentInstrumentsOrMetrics_WhenCompared_ThenTheyNeverPair()
    {
        ClaimWindow a = new(Ko, "price", T0, T0.AddDays(10));
        ComparableClaims.AreComparable(a, a with { Metric = "return" }).ShouldBeFalse();
        ComparableClaims.AreComparable(a, a with { Instrument = InstrumentRef.Create("NYSE", "PEP") }).ShouldBeFalse();
    }

    [Fact]
    public void GivenAnyTwoWindows_WhenCompared_ThenTheRuleIsSymmetric()
    {
        Gen<ClaimWindow> windows = Gen.Select(Gen.Int[0, 200], Gen.Int[0, 200], (s, len) => new ClaimWindow(Ko, "price", T0.AddDays(s), T0.AddDays(s + len)));
        Gen.Select(windows, windows).Sample((a, b) => ComparableClaims.AreComparable(a, b) == ComparableClaims.AreComparable(b, a));
    }

    [Fact]
    public void GivenAWellCalibratedRecord_WhenAudited_ThenTheErrorIsZeroAndProbabilitiesAreUnchanged()
    {
        // Arrange: 100 claims at 0.75 of which 75 came true.
        (Probability, bool)[] record = [.. Enumerable.Range(0, 100).Select(i => (Probability.FromDouble(0.75), i < 75))];

        // Act
        double error = Calibration.Error(record);

        // Assert
        error.ShouldBe(0, 1e-12);
        Calibration.ConsensusProbability(Probability.FromDouble(0.9), error, 100).ShouldBe(Probability.FromDouble(0.9));
    }

    [Fact]
    public void GivenAnOverconfidentRecordOf50_WhenAudited_ThenConsensusProbabilitiesShrinkTowardHalf()
    {
        // Arrange: 50 claims at 0.9 of which half came true (error 0.4).
        (Probability, bool)[] record = [.. Enumerable.Range(0, 50).Select(i => (Probability.FromDouble(0.9), i % 2 == 0))];
        double error = Calibration.Error(record);

        // Act
        Probability consensus = Calibration.ConsensusProbability(Probability.FromDouble(0.9), error, record.Length);

        // Assert
        error.ShouldBe(0.4, 1e-9);
        consensus.ShouldBe(Probability.FromDouble(0.5 + (0.4 * 0.15 / 0.4)));
        Calibration.ConsensusProbability(Probability.FromDouble(0.9), error, 49).ShouldBe(Probability.FromDouble(0.9));
    }

    [Fact]
    public void GivenAnyAuditedProbability_WhenShrunk_ThenItNeverMovesAwayFromHalf()
    {
        Gen.Select(Gen.Int[0, 10_000], Gen.Double[0, 1], Gen.Int[0, 500]).Sample((bp, error, n) =>
        {
            Probability p = new(bp);
            Probability shrunk = Calibration.ConsensusProbability(p, error, n);
            Math.Abs(shrunk.BasisPoints - 5_000).ShouldBeLessThanOrEqualTo(Math.Abs(bp - 5_000));
        });
    }
}
