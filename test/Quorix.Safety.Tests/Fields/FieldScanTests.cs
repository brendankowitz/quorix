// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Safety.Classification;
using Quorix.Safety.Evidence;
using Quorix.Safety.Fields;

namespace Quorix.Safety.Tests.Fields;

/// <summary>The one-field scan the write pipeline and offline pre-checks share.</summary>
public sealed class FieldScanTests
{
    private readonly HeuristicContentClassifier _classifier = new();

    private readonly EvidenceLinkPolicy _links = new(new EvidenceLinkPolicyOptions());

    [Theory]
    [InlineData("Margin of safety QXCANARY-7F3A9C held", FieldRule.FreeText)]
    [InlineData("QXCANARY-B2E41D", FieldRule.Name)]
    [InlineData("sha256:QXCANARY-51C0AA", FieldRule.EvidenceReference)]
    [InlineData("https://www.sec.gov/QXCANARY-7F3A9C", FieldRule.EvidenceUrl)]
    public void GivenACanaryTokenInAnySlot_WhenScanned_ThenItIsFound(string value, FieldRule rule)
    {
        FieldScanResult scan = FieldScan.Inspect("field", value, rule, markedAsLead: false, _classifier, _links);

        scan.Canary.ShouldNotBeNull();
    }

    [Fact]
    public void GivenAnAllowlistedUrlAndPlainProse_WhenScanned_ThenNothingIsFound()
    {
        FieldScanResult url = FieldScan.Inspect("evidence[0].ref", "https://www.sec.gov/x", FieldRule.EvidenceUrl, false, _classifier, _links);
        url.Problems.ShouldBeEmpty();
        url.Canary.ShouldBeNull();
        FieldScanResult prose = FieldScan.Inspect("body", "Cash covers two years of the dividend.", FieldRule.FreeText, false, _classifier, _links);
        prose.Problems.ShouldBeEmpty();
        prose.Canary.ShouldBeNull();
    }

    [Fact]
    public void GivenALinkInProseOrAnOffListHost_WhenScanned_ThenEachIsAProblem()
    {
        FieldScan.Inspect("body", "See [the filing](https://www.sec.gov/x).", FieldRule.FreeText, false, _classifier, _links).Problems.ShouldNotBeEmpty();
        FieldScan.Inspect("evidence[0].ref", "https://blog.example.com/x", FieldRule.EvidenceUrl, false, _classifier, _links).Problems.ShouldNotBeEmpty();
        FieldScan.Inspect("evidence[0].ref", "https://blog.example.com/x", FieldRule.EvidenceUrl, true, _classifier, _links).Problems.ShouldBeEmpty();
    }
}
