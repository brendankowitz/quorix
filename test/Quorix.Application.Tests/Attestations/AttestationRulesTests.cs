// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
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

    [Fact]
    public void GivenATouchClaim_WhenTheValuesDiffer_ThenTheStanceAloneDecides() =>
        IsRight("price", ClaimTest.Touch, Verdict.Rejected, AttestationStance.Dispute, 200, 150).ShouldBe(true);

    [Theory]
    [InlineData(Verdict.Pending)]
    [InlineData(Verdict.Inconclusive)]
    public void GivenNoDecidedVerdict_WhenScored_ThenItIsNeitherRightNorWrong(Verdict verdict) =>
        IsRight("price", ClaimTest.At, verdict, AttestationStance.Confirm, 200, 200).ShouldBeNull();

    private static bool? IsRight(string metric, ClaimTest test, Verdict verdict, AttestationStance stance, decimal official, decimal reported)
    {
        Claim claim = new(TestHost.NewId(), ClaimKind.Claim, metric, ComparisonOp.Gt, MetricValue.FromDecimal(1m), test, By, new Probability(5_000), null);
        AttestedReport report = new(stance, MetricValue.FromDecimal(reported), null, By, null, null, AttestationSourceKind.Other, "source", By);
        ClaimResolution resolution = new(claim.Id, new VersionRef(TestHost.NewId(), 1), verdict, By, null, MetricValue.FromDecimal(official), ClaimVerification.ByResolver("test", "reference", By));
        return AttestationRules.IsRight(report, claim, resolution, AttestationOptions.Default);
    }
}
