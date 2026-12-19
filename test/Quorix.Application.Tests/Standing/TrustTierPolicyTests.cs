// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Application.Standing;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Standing;

public sealed class TrustTierPolicyTests
{
    private static readonly DateTimeOffset Now = TestHost.Start;

    [Theory]
    [InlineData(13, 10, false, TrustTier.Probation)]
    [InlineData(14, 9, false, TrustTier.Probation)]
    [InlineData(14, 10, false, TrustTier.Active)]
    [InlineData(365, 100, false, TrustTier.Active)]
    [InlineData(365, 100, true, TrustTier.Trusted)]
    public void GivenATrackRecord_WhenTheTierIsReviewed_ThenTheEarnedTierFollowsTheThresholds(int days, int resolved, bool verified, TrustTier expected)
    {
        TrustTierPolicy.Earned(new AgentTrackRecord(Now.AddDays(-days), resolved, null, verified), Now).ShouldBe(expected);
    }

    [Fact]
    public void GivenAnUpheldViolation_WhenTheTierIsReviewed_ThenTheAgentStaysOnProbation()
    {
        TrustTierPolicy.Earned(new AgentTrackRecord(Now.AddDays(-30), 50, Now.AddDays(-1), false), Now).ShouldBe(TrustTier.Probation);
    }

    [Fact]
    public void GivenASanctionTier_WhenReviewedWithAnyRecord_ThenTheReviewNeverLiftsIt()
    {
        Gen.Select(Gen.Int[4, 6].Select(i => (TrustTier)i), Gen.Int[0, 1_000], Gen.Int[0, 2_000], Gen.Bool).Sample(
            (tier, resolved, days, verified) =>
                TrustTierPolicy.Next(tier, new AgentTrackRecord(Now.AddDays(-days), resolved, null, verified), Now) == tier,
            iter: 300);
    }
}
