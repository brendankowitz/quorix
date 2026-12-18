// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Tests.Identifiers;

public sealed class NodeRefTests
{
    [Fact]
    public void GivenAnyNodeReference_WhenDisplayedAndParsed_ThenItRoundTrips()
    {
        Gen.Select(Gen.Enum<NodeType>(), Gen.ULong).Sample((type, value) =>
        {
            // Arrange
            NodeRef reference = new(type, new QxId(value));

            // Act
            bool parsed = NodeRef.TryParse(reference.ToString(), out NodeRef back);

            // Assert
            parsed.ShouldBeTrue();
            back.ShouldBe(reference);
        });
    }

    [Fact]
    public void GivenEveryNodeType_WhenPrefixesAreListed_ThenTheyAreDistinctTwoLetterCodes()
    {
        // Act
        string[] prefixes = [.. Enum.GetValues<NodeType>().Select(t => t.Prefix())];

        // Assert
        prefixes.Distinct().Count().ShouldBe(prefixes.Length);
        prefixes.ShouldAllBe(p => p.Length == 2);
        NodeType.Thesis.Prefix().ShouldBe("th");
        NodeType.Learning.Prefix().ShouldBe("ln");
    }

    [Theory]
    [InlineData("zz_0000000000000")]
    [InlineData("th0000000000000")]
    [InlineData("th_000000000000")]
    [InlineData("")]
    public void GivenMalformedText_WhenParsed_ThenItIsRejected(string text)
    {
        NodeRef.TryParse(text, out _).ShouldBeFalse();
    }
}
