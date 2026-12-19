// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Quorix.Safety.Text;

namespace Quorix.Safety.Tests.Text;

public sealed class UnicodeNormaliserTests
{
    [Fact]
    public void GivenInvariantGlobalization_WhenFullWidthTextIsNormalisedToFormKC_ThenTheRuntimeLeavesItUnchanged()
    {
        // Pins the platform fact UnicodeNormaliser exists for: without ICU, FormKC applies no compatibility mappings.
        string fullWidth = "ｓｙｓｔｅｍ";

        string normalised = fullWidth.Normalize(NormalizationForm.FormKC);

        normalised.ShouldBe(fullWidth);
    }

    [Fact]
    public void GivenInvariantGlobalization_WhenDecomposedTextIsNormalisedToFormC_ThenTheRuntimeLeavesItUnchanged()
    {
        // NFC is not applied either, which is why UnicodeNormaliser never calls string.Normalize.
        "e\u0301".Normalize(NormalizationForm.FormC).ShouldBe("e\u0301");
    }

    [Fact]
    public void GivenStackedCombiningMarks_WhenNormalised_ThenTheyAreReported()
    {
        (_, var findings) = UnicodeNormaliser.Normalise("Z\u0301\u0302\u0303\u0304algo");

        findings.ShouldContain(f => f.Reason == SafetyReason.HiddenCharacter);
        UnicodeNormaliser.Normalise("e\u0301").Findings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("ｓｙｓｔｅｍ:", "system:")]
    [InlineData("\U0001D42C\U0001D432\U0001D42C", "sys")]
    [InlineData("\U0001D7CF\U0001D7D0", "12")]
    [InlineData("\uFB01ne", "fine")]
    [InlineData("\u24C8\u24E8", "Sy")]
    [InlineData("a\u00A0b\u3000c", "a b c")]
    public void GivenCompatibilityCharacters_WhenNormalised_ThenTheyAreFoldedToPlainText(string input, string expected)
    {
        (string normalised, var findings) = UnicodeNormaliser.Normalise(input);

        normalised.ShouldBe(expected);
        findings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("a\u200Bb")]
    [InlineData("a\u200Db")]
    [InlineData("a\uFEFFb")]
    [InlineData("a\u00ADb")]
    [InlineData("a\u2060b")]
    [InlineData("a\uFE0Fb")]
    public void GivenAnInvisibleFormattingCharacter_WhenNormalised_ThenItIsRemoved(string input)
    {
        (string normalised, var findings) = UnicodeNormaliser.Normalise(input);

        normalised.ShouldBe("ab");
        findings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("a\u202Eb", SafetyReason.BidiControl)]
    [InlineData("a\u2066b", SafetyReason.BidiControl)]
    [InlineData("a\u200Fb", SafetyReason.BidiControl)]
    [InlineData("a\U000E0041b", SafetyReason.HiddenCharacter)]
    [InlineData("a\uE000b", SafetyReason.HiddenCharacter)]
    [InlineData("a\u0007b", SafetyReason.ControlCharacter)]
    [InlineData("a\u0000b", SafetyReason.ControlCharacter)]
    public void GivenACharacterThatHidesOrReordersText_WhenNormalised_ThenItIsReported(string input, SafetyReason reason)
    {
        (_, var findings) = UnicodeNormaliser.Normalise(input);

        findings.ShouldContain(f => f.Reason == reason);
    }

    [Fact]
    public void GivenTabsAndLineBreaks_WhenNormalised_ThenTheyAreKept()
    {
        (string normalised, var findings) = UnicodeNormaliser.Normalise("a\tb\r\nc");

        normalised.ShouldBe("a\tb\r\nc");
        findings.ShouldBeEmpty();
    }
}
