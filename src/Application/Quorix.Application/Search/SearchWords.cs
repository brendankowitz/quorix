// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using System.Text;
using Quorix.Application.Features.AgentReads;
using Quorix.Safety.Text;

namespace Quorix.Application.Search;

/// <summary>
/// The words keyword search compares. The query and the text go through this one function, so they fold alike:
/// normalised, lower case, accents dropped, look-alike letters read as the Latin they imitate (<see cref="Confusables.Skeleton"/>), then
/// split into runs of letters and digits (<see cref="SearchText.Words"/>).
/// </summary>
public static class SearchWords
{
    /// <summary>
    /// The version of these rules, the first part of every index key. Raise it with any change to what
    /// <see cref="Of"/> or <see cref="IsCommon"/> returns, the look-alike table included, then run
    /// <c>search-index-rebuild</c>: rows of other versions are never read.
    /// </summary>
    public const int RulesVersion = 1;

    /// <summary>The most characters of a word that count: a longer word is compared by its first ones.</summary>
    public const int MaxWordLength = 64;

    private const int LongS = 0x017F;

    // Words so frequent that their lists would hold most items. Chosen by hand; none is a market or finance term.
    private static readonly FrozenSet<string> Common = FrozenSet.ToFrozenSet(
        ["a", "an", "and", "are", "as", "at", "be", "but", "by", "for", "from", "has", "have", "if", "in", "into", "is", "it", "its", "no", "not", "of", "on", "or", "than", "that", "the", "their", "then", "there", "these", "this", "to", "was", "were", "will", "with"],
        StringComparer.Ordinal);

    // The skeleton already drops an accent typed after its letter, and a letter with the accent built in looks the same.
    // string.Normalize does nothing here: see UnicodeNormaliser.
    private static readonly FrozenDictionary<char, char> Accented = AccentTable.Entries
        .SelectMany(e => e.Accented, (e, accented) => (accented, e.Plain))
        .ToFrozenDictionary(p => p.accented, p => p.Plain);

    /// <summary>The distinct words of <paramref name="texts"/>, in the order they first appear, common ones included.</summary>
    public static IReadOnlyList<string> Of(params IEnumerable<string?> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<string> words = [];
        foreach (string text in texts.Where(t => !string.IsNullOrEmpty(t))!)
        {
            foreach (string word in Split(text))
            {
                if (seen.Add(word))
                {
                    words.Add(word);
                }
            }
        }

        return words;
    }

    /// <summary>True when <paramref name="text"/> is a single word; a word that is repeated is several.</summary>
    public static bool IsOneWord(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Split(text).Take(2).Count() == 1;
    }

    /// <summary>True for a word that is indexed only when it is a whole symbol. A query of several words leaves it out and says so.</summary>
    public static bool IsCommon(string word) => Common.Contains(word);

    /// <summary>The index key of a word.</summary>
    public static string Key(string word) => $"{RulesVersion}:{word}";

    private static IEnumerable<string> Split(string text) =>
        SearchText.Words(ReadAsLatin(WithoutAccents(FoldCase(UnicodeNormaliser.Normalise(text).Normalised)))).Select(Shorten);

    // Through the capital, because a letter can have two small forms, as the Greek sigma has. The long s is named, because
    // .NET gives it no capital. Marks stay: the capital of one of them is a letter.
    private static string FoldCase(string text)
    {
        StringBuilder folded = new(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            folded.Append((rune.Value == LongS ? new Rune('s')
                : Rune.IsLetter(rune) ? Rune.ToLowerInvariant(Rune.ToUpperInvariant(rune))
                : rune).ToString());
        }

        return folded.ToString();
    }

    // A letter whose small form imitates no Latin letter is read as its capital is, in either case: "\u0412\u0422\u0421" in
    // Cyrillic is BTC, and folding must not depend on the case. Where the two forms imitate different letters (Greek nu
    // and upsilon, the Cyrillic palochka) the small one decides.
    private static string ReadAsLatin(string lowerCase)
    {
        StringBuilder folded = new(lowerCase.Length);
        foreach (Rune rune in lowerCase.EnumerateRunes())
        {
            if (rune.IsAscii)
            {
                folded.Append((char)rune.Value);
                continue;
            }

            string small = rune.ToString();
            string read = Confusables.Skeleton(small);
            if (read == small)
            {
                string capital = Rune.ToUpperInvariant(rune).ToString();
                string readCapital = Confusables.Skeleton(capital);
                read = readCapital == capital ? small : readCapital;
            }

            folded.Append(read.ToLowerInvariant());
        }

        return folded.ToString();
    }

    private static string WithoutAccents(string text) =>
        string.Create(text.Length, text, static (folded, source) =>
        {
            for (int i = 0; i < folded.Length; i++)
            {
                folded[i] = Accented.GetValueOrDefault(source[i], source[i]);
            }
        });

    private static string Shorten(string word)
    {
        if (word.Length <= MaxWordLength)
        {
            return word;
        }

        // By rune, so a letter outside the Basic Multilingual Plane is never cut in half.
        StringBuilder kept = new(MaxWordLength);
        foreach (Rune rune in word.EnumerateRunes())
        {
            if (kept.Length + rune.Utf16SequenceLength > MaxWordLength)
            {
                break;
            }

            kept.Append(rune.ToString());
        }

        return kept.ToString();
    }
}
