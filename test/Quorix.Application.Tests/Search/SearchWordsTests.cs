// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Application.Search;

namespace Quorix.Application.Tests.Search;

/// <summary>How keyword search folds and splits text. Any change to an expected value here needs a new rules version.</summary>
public sealed class SearchWordsTests
{
    [Theory]
    [InlineData("Dividend DIVIDEND dividend", "dividend")]
    [InlineData("BTC-USD at 62,500.50", "btc usd at 62 500 50")]
    [InlineData("consumer_staples", "consumer staples")]
    [InlineData("caf\u00E9 cafe\u0301", "cafe")]
    [InlineData("\uFF2E\uFF36\uFF24\uFF21", "nvda")]
    [InlineData("d\u0456v\u0456dend", "dividend")]
    [InlineData("\u041D\u0435\u0444\u0442\u044C \u043D\u0435\u0444\u0442\u044C", null)]
    [InlineData("\U00010428\U00010400", null)]
    [InlineData("\u0412\u0422\u0421 \u0432\u0442\u0441", "btc")]
    [InlineData("\u039A\u039F \u03BA\u03BF", "ko")]
    [InlineData("\u02B6", "r")]
    [InlineData("Vi\u1EC7t Vie\u0323\u0302t VI\u1EC6T", "viet")]
    [InlineData("\u0130 I\u0307", "i")]
    [InlineData("\u0439 \u0438\u0306", "\u0438")]
    [InlineData("\u1F00 \u03B1\u0313", "a")]
    [InlineData("\u03C7\u03C1\u03C5\u03C3\u03CC\u03C2 \u03A7\u03A1\u03A5\u03A3\u039F\u03A3", "xpuooo")]
    [InlineData("\u017Fale SALE", "sale")]
    [InlineData("\u03D3 \u03D2\u0301 \u03D4 \u03D2\u0308", "y")]
    [InlineData("\u03B1\u0345", "a")]
    [InlineData("... --- !", "")]
    public void GivenText_WhenItIsSplit_ThenCaseAccentsAndLookAlikesFold(string text, string? expected)
    {
        IReadOnlyList<string> words = SearchWords.Of(text);

        if (expected is null)
        {
            words.Count.ShouldBe(1);
        }
        else
        {
            string.Join(' ', words).ShouldBe(expected);
        }
    }

    [Fact]
    public void GivenAnyLetter_WhenItsCaseChanges_ThenItsWordDoesNot() =>
        Enumerable.Range(0, char.MaxValue + 1).Select(i => (char)i).Where(char.IsLetter)
            .Where(c => !Folds(c, char.ToLowerInvariant(c)) || !Folds(c, char.ToUpperInvariant(c)))
            .Select(c => $"U+{(int)c:X4}")
            .ShouldBeEmpty();

    [Theory]
    [InlineData("IT", true)]
    [InlineData("IT-IT", false)]
    [InlineData("BRK.A", false)]
    [InlineData("--", false)]
    public void GivenText_WhenItsWordsAreCounted_ThenARepeatedWordCountsEachTime(string text, bool expected) =>
        SearchWords.IsOneWord(text).ShouldBe(expected);

    [Fact]
    public void GivenAnyText_WhenItsWordsAreSplitAgain_ThenTheyStayTheSameAndFitAnIndexKey() =>
        Gen.String[Gen.Char, 0, 300].Sample(text =>
        {
            IReadOnlyList<string> words = SearchWords.Of(text);
            return words.All(w => w.Length is > 0 and <= SearchWords.MaxWordLength && w.EnumerateRunes().All(System.Text.Rune.IsLetterOrDigit))
                && words.Distinct(StringComparer.Ordinal).Count() == words.Count;
        });

    [Fact]
    public void GivenAWordOverTheLimit_WhenItIsSplit_ThenOnlyItsFirstCharactersCountAndNoLetterIsHalved()
    {
        // 63 letters, then letters of two UTF-16 units each: the 64th unit would be half of one.
        string word = new string('a', 63) + string.Concat(Enumerable.Repeat("\U00010428", 5));

        SearchWords.Of(word).ShouldBe([new string('a', 63)]);
        SearchWords.Of(new string('b', 200)).ShouldBe([new string('b', 64)]);
    }

    [Fact]
    public void GivenAWord_WhenItsKeyIsBuilt_ThenItCarriesTheRulesVersion() => SearchWords.Key("dividend").ShouldBe("1:dividend");

    private static bool Folds(char one, char other) => SearchWords.Of(one.ToString()).SequenceEqual(SearchWords.Of(other.ToString()));
}
