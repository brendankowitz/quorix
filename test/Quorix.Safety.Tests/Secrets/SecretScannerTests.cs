// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Safety.Secrets;
using Quorix.Safety.Text;

namespace Quorix.Safety.Tests.Secrets;

public sealed class SecretScannerTests
{
    [Theory]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nabc")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----")]
    [InlineData("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U")]
    [InlineData("AKIAIOSFODNN7EXAMPLE")]
    [InlineData("aws_secret_access_key = abc")]
    [InlineData("AI" + "zaSyA1234567890abcdefghijklmnopqrstuv")]
    [InlineData("ya29.a0AfH6SMBxxxxxxxxxxxxxxxxxxxx")]
    [InlineData("DefaultEndpointsProtocol=https;AccountName=x")]
    [InlineData("AccountKey=Zm9vYmFyYmF6cXV4cXV1eHh5enp5")]
    [InlineData("https://acct.blob.core.windows.net/c/b?sv=2020&sig=abcdEFGH1234ijklMNOP%2B")]
    [InlineData("gh" + "p_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("github" + "_pat_11ABCDEFG0123456789_abcdefghijklmnop")]
    [InlineData("xo" + "xb-1234567890-abcdefghij")]
    [InlineData("https://hooks.slack.com/services/T000/B000/XXXX")]
    [InlineData("sk-" + "proj-abcdefghijklmnopqrstuvwxyz012345")]
    [InlineData("sk-" + "ant-api03-abcdefghijklmnopqrstuvwxyz012345")]
    [InlineData("sk_" + "live_abcdefghijklmnop1234")]
    [InlineData("Authorization: Bearer abcdefghijklmnopqrstuvwxyz0123")]
    [InlineData("https://user:hunter2@example.com/")]
    [InlineData("password: Tr0ub4dorX3xKq9Zp2Lm7")]
    [InlineData("api_key=q8Fz3LmN0pR7sT2vW5xY9aB")]
    [InlineData("password=QwErTyUiOpAsDfGhJkLzXcVbNm")]
    [InlineData("password=qwertyuiopasdfghjklzxcvbnm")]
    [InlineData("secret: zQxWvKpLmNbRtYuHjGfD")]
    [InlineData("qx" + "at.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi")]
    [InlineData("I used " + "qx" + "at.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi" + " to call the API")]
    [InlineData("https://www.sec.gov/x?ref=" + "qx" + "at.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi" + "&p=2")]
    [InlineData("QX" + "AT.01jf8zk3m5n7p.Zm9vYmFyYmF6cXV4cXV1eHh5")]
    [InlineData("see_qx" + "at.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEy")]
    [InlineData("qx" + "os.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi")]
    [InlineData("cookie: __Host-qx_owner=" + "qx" + "os.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi" + "; Path=/")]
    [InlineData("see_qx" + "os.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5")]
    [InlineData("QX" + "OS.01jf8zk3m5n7p.abcdefghijklmnopqrst")]
    [InlineData("qx" + "os.01JF8ZK3M5N7P.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("qx" + "at.01JF8ZK3M5N7P.abcdefghijklmnopqrstuvwxyzabcdefghijklmnopq")]
    [InlineData("ceremony " + "q1" + ".0a1b2c3d.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi")]
    [InlineData("q1" + ".0a1b2c3d.abcdefghijklmnopqrst")]
    public void GivenCredentialLikeText_WhenScanned_ThenItIsFound(string text)
    {
        SafetyFinding? finding = SecretScanner.Scan(text);

        finding.ShouldNotBeNull();
        finding.Reason.ShouldBe(SafetyReason.Secret);
    }

    [Theory]
    [InlineData("The password policy at the bank was weak.")]
    [InlineData("Token economics: supply 21000000, halving every 4 years.")]
    [InlineData("Normalised ROE above required return for five years.")]
    [InlineData("api_key rotation is an operational risk for the exchange")]
    [InlineData("password: see docs")]
    [InlineData("Token Interoperability across chains is limited.")]
    [InlineData("The secret: well-documented-practice. Nothing more.")]
    [InlineData("Credential compartmentalization reduces exposure.")]
    [InlineData("auth: see.documentation.below")]
    [InlineData("Quorix tokens start with qx" + "at and expire in 15 minutes.")]
    [InlineData("The prefix qx" + "at.foo is reserved.")]
    [InlineData("qx" + "at.01JF8ZK3M5N7P.short")]
    [InlineData("qx" + "at.01JF8ZK3M5N7.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEy")]
    [InlineData("Owner sessions start with qx" + "os and last 12 hours.")]
    [InlineData("The prefix qx" + "os.foo is reserved.")]
    [InlineData("qx" + "os.01JF8ZK3M5N7P.short")]
    [InlineData("qx" + "os.01JF8ZK3M5N7.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEy")]
    [InlineData("Q1.2026.results-were-better-than-expected")]
    [InlineData("q1.revenue.international-expansion-continues")]
    [InlineData("In q1.0a1b2c3d.short the key ID is eight hex digits.")]
    public void GivenOrdinaryProse_WhenScanned_ThenNothingIsFound(string text)
    {
        SecretScanner.Scan(text).ShouldBeNull();
    }

    [Fact]
    public void GivenRepeatedCharacters_WhenEntropyIsComputed_ThenItIsZero()
    {
        SecretScanner.ShannonEntropy("aaaaaaaa").ShouldBe(0);
        SecretScanner.ShannonEntropy("abcd").ShouldBe(2, 1e-9);
    }

    [Theory]
    [InlineData("a.")]
    [InlineData("g-")]
    [InlineData("ab-cd.")]
    public void GivenAVeryLongRunOfSchemeCharacters_WhenACredentialUrlFollows_ThenItIsFoundWithoutTimingOut(string unit)
    {
        // Before the scheme was bounded this was quadratic: about three seconds for 600,000 characters, so
        // the match timed out instead of finding the credential.
        string text = string.Concat(Enumerable.Repeat(unit, 600_000 / unit.Length)) + " https://user:hunter2@example.com/";

        SafetyFinding? finding = SecretScanner.Scan(text);

        finding.ShouldNotBeNull().Reason.ShouldBe(SafetyReason.Secret);
    }

    [Theory]
    [InlineData("svn+ssh://deploy:s3cret@host")]
    [InlineData("averyveryveryveryveryveryveryveryveryveryveryveryveryveryveryverylongscheme://u:p@host")]
    [InlineData("1-a://user:hunter2@host")]
    [InlineData("-://user:hunter2@host")]
    public void GivenCredentialsAfterAnyScheme_WhenScanned_ThenTheyAreFound(string text)
    {
        SecretScanner.Scan(text).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("-")]
    [InlineData(".")]
    [InlineData("9")]
    public void GivenASchemeWhoseTailHasNoLetter_WhenCredentialsFollow_ThenTheyAreFound(string filler)
    {
        string text = "Notes: a" + string.Concat(Enumerable.Repeat(filler, 64)) + "://user:hunter2@host";

        SecretScanner.Scan(text).ShouldNotBeNull().Reason.ShouldBe(SafetyReason.Secret);
    }
}
