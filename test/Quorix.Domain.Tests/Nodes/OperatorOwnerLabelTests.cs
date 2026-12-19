// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Tests.Nodes;

public sealed class OperatorOwnerLabelTests
{
    private static readonly Gen<string> Words =
        Gen.String[Gen.Char["abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-"], 1, 8]
            .Where(w => char.IsAsciiLetterOrDigit(w[0]))
            .Array[1, 4]
            .Select(words => string.Join(' ', words))
            .Where(label => label.Length <= OperatorOwnerLabel.MaxLength);

    [Fact]
    public void GivenAnyValidLabel_WhenItsCaseAndSpacingChange_ThenItHasTheSameKey() =>
        Gen.Select(Words, Gen.Int[0, 3], Gen.Bool).Sample((label, padding, upper) =>
        {
            string variant = new string(' ', padding) + (upper ? label.ToUpperInvariant() : label.ToLowerInvariant()).Replace(" ", "  ", StringComparison.Ordinal) + new string(' ', padding);
            OperatorOwnerLabel.TryParse(label, out OperatorOwnerLabel? original).ShouldBeTrue();
            OperatorOwnerLabel.TryParse(variant, out OperatorOwnerLabel? changed).ShouldBeTrue();
            changed.Key.ShouldBe(original.Key);
            original.DisplayName.ShouldBe(label);
            original.Key.Length.ShouldBe(64);
            original.Key.ShouldBe(original.Key.ToLowerInvariant());
        });

    [Fact]
    public void GivenAnyTwoValidLabelsThatDifferBeyondCaseAndSpacing_WhenParsed_ThenTheirKeysDiffer() =>
        Gen.Select(Words, Words).Where((a, b) => !string.Equals(a, b, StringComparison.OrdinalIgnoreCase)).Sample((a, b) =>
        {
            OperatorOwnerLabel.TryParse(a, out OperatorOwnerLabel? first).ShouldBeTrue();
            OperatorOwnerLabel.TryParse(b, out OperatorOwnerLabel? second).ShouldBeTrue();
            first.Key.ShouldNotBe(second.Key);
        });

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-leading")]
    [InlineData("owner@example.com")]
    [InlineData("tab\there")]
    [InlineData("line\nbreak")]
    [InlineData("zero\u200Bwidth")]
    [InlineData("Ünïcode")]
    [InlineData("<b>bold</b>")]
    [InlineData("https://example.com")]
    public void GivenALabelOutsideTheRule_WhenParsed_ThenItIsRefused(string? raw) =>
        OperatorOwnerLabel.TryParse(raw, out _).ShouldBeFalse();

    [Fact]
    public void GivenALabelOfTheMaximumLength_WhenOneCharacterLonger_ThenItIsRefused()
    {
        OperatorOwnerLabel.TryParse(new string('a', OperatorOwnerLabel.MaxLength), out _).ShouldBeTrue();
        OperatorOwnerLabel.TryParse(new string('a', OperatorOwnerLabel.MaxLength + 1), out _).ShouldBeFalse();
    }
}
