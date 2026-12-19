// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Network;

namespace Quorix.Domain.Tests.Network;

public sealed class NetworkPrefixTests
{
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7/32")]
    [InlineData("203.0.113.7/24", "203.0.113.0/24")]
    [InlineData("2001:db8::1", "2001:db8::/64")]
    public void GivenABareOrHostBitsAddress_WhenParsed_ThenItIsTheCanonicalNetwork(string text, string expected)
    {
        // Act
        bool parsed = NetworkPrefix.TryParse(text, out NetworkPrefix prefix);

        // Assert
        parsed.ShouldBeTrue();
        prefix.ToString().ShouldBe(expected);
    }

    [Theory]
    [InlineData("::ffff:198.51.100.0/120", "198.51.100.0/24")]
    [InlineData("::ffff:198.51.100.7/128", "198.51.100.7/32")]
    [InlineData("::ffff:198.51.100.7/120", "198.51.100.0/24")]
    [InlineData("::ffff:198.51.100.7", "198.51.100.7/32")]
    public void GivenAnIPv4MappedNetwork_WhenParsed_ThenItIsTheEquivalentIPv4Network(string text, string expected)
    {
        // Act
        bool parsed = NetworkPrefix.TryParse(text, out NetworkPrefix prefix);

        // Assert
        parsed.ShouldBeTrue();
        prefix.ToString().ShouldBe(expected);
    }

    [Theory]
    [InlineData("::ffff:0:0/95")]
    [InlineData("::ffff:198.51.100.0/64")]
    [InlineData("fe80::1%2")]
    [InlineData("fe80::1%2/64")]
    [InlineData("203.0.113.0/33")]
    [InlineData("nonsense")]
    public void GivenAPrefixWiderThanTheMappedRangeOrAScopedAddress_WhenParsed_ThenItIsRefused(string text) =>
        NetworkPrefix.TryParse(text, out _).ShouldBeFalse();
}
