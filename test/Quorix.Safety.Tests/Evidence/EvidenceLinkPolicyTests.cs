// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Safety.Evidence;

namespace Quorix.Safety.Tests.Evidence;

public sealed class EvidenceLinkPolicyTests
{
    private readonly EvidenceLinkPolicy _policy = new(new EvidenceLinkPolicyOptions { Configured = ["example-research.org"] });

    [Theory]
    [InlineData("https://www.sec.gov/Archives/edgar/data/21344/x.htm", EvidenceSourceTier.Regulator)]
    [InlineData("https://sec.gov/x", EvidenceSourceTier.Regulator)]
    [InlineData("https://www.sec.gov/cgi-bin/browse?company=coca%2Dcola%20co", EvidenceSourceTier.Regulator)]
    [InlineData("https://www.asx.com.au/markets", EvidenceSourceTier.Exchange)]
    [InlineData("https://data.example-research.org/a", EvidenceSourceTier.Configured)]
    public void GivenAnAllowlistedHttpsUrl_WhenChecked_ThenItIsAcceptedWithItsTier(string url, EvidenceSourceTier tier)
    {
        EvidenceLinkCheck check = _policy.Check(url, markedAsLead: false);

        check.IsAccepted.ShouldBeTrue();
        check.Tier.ShouldBe(tier);
    }

    [Fact]
    public void GivenAnOffListHost_WhenNotMarkedAsALead_ThenItIsRefusedWithAHint()
    {
        EvidenceLinkCheck check = _policy.Check("https://blog.example.com/post", markedAsLead: false);

        check.IsAccepted.ShouldBeFalse();
        check.Rejection.ShouldNotBeNull().ShouldContain("lead");
        check.Rejection.ShouldNotContain("blog.example.com");
    }

    [Fact]
    public void GivenAnOffListHost_WhenMarkedAsALead_ThenItIsAcceptedAsALead()
    {
        EvidenceLinkCheck check = _policy.Check("https://blog.example.com/post", markedAsLead: true);

        check.IsAccepted.ShouldBeTrue();
        check.Tier.ShouldBe(EvidenceSourceTier.Lead);
    }

    [Theory]
    [InlineData("http://sec.gov/x")]
    [InlineData("ftp://sec.gov/x")]
    [InlineData("https://user:pw@sec.gov/x")]
    [InlineData("https://sec.gov:8443/x")]
    [InlineData("https://127.0.0.1/x")]
    [InlineData("https://[::1]/x")]
    [InlineData("https://localhost/x")]
    [InlineData("https://intranet/x")]
    [InlineData("https://sec.gov.evil.example/x")]
    [InlineData("https://evilsec.gov/x")]
    [InlineData("https://sec.gov/x?token=gh" + "p_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("https://sec.gov/x?token=gh" + "p%5Fabcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("https://sec.gov/x?token=%67%68%70%5F" + "abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("https://sec.gov/x?token=gh" + "p%255Fabcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("https://sec.gov/x?token=gh" + "p%25255Fabcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("https://sec.gov/x?ref=qx" + "at.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi")]
    [InlineData("https://sec.gov/x?ref=qx" + "at%2E01JF8ZK3M5N7P%2EZm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi")]
    [InlineData("https://sec.gov/x?ref=%71%78%61%74%2E01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi")]
    [InlineData("https://sec.gov/x?ref=qx" + "at%252E01JF8ZK3M5N7P%252EZm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi")]
    [InlineData("https://sec.gov/\u202Ex")]
    [InlineData("sec.gov/x")]
    public void GivenAnUnsafeOrOffListUrl_WhenCheckedWithoutLead_ThenItIsRefused(string url)
    {
        _policy.Check(url, markedAsLead: false).IsAccepted.ShouldBeFalse();
    }

    [Theory]
    [InlineData("http://example.com/x")]
    [InlineData("https://user:pw@example.com/x")]
    [InlineData("https://10.0.0.1/x")]
    public void GivenAnUnsafeUrl_WhenMarkedAsALead_ThenItIsStillRefused(string url)
    {
        _policy.Check(url, markedAsLead: true).IsAccepted.ShouldBeFalse();
    }
}
