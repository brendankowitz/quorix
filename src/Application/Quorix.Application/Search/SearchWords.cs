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

    // Words so frequent that their lists would hold most items. Chosen by hand; none is a market or finance term.
    private static readonly FrozenSet<string> Common = FrozenSet.ToFrozenSet(
        ["a", "an", "and", "are", "as", "at", "be", "but", "by", "for", "from", "has", "have", "if", "in", "into", "is", "it", "its", "no", "not", "of", "on", "or", "than", "that", "the", "their", "then", "there", "these", "this", "to", "was", "were", "will", "with"],
        StringComparer.Ordinal);

    // Lower-case Latin letters with an accent built in (Latin-1, Latin Extended-A, Romanian), by their plain letter. The
    // skeleton already drops an accent typed after its letter, and both look the same. string.Normalize does nothing
    // here: see UnicodeNormaliser.
    private static readonly FrozenDictionary<char, char> Accented = new Dictionary<char, string>
    {
        ['a'] = "\u00E0\u00E1\u00E2\u00E3\u00E4\u00E5\u0101\u0103\u0105",
        ['c'] = "\u00E7\u0107\u0109\u010B\u010D",
        ['d'] = "\u010F",
        ['e'] = "\u00E8\u00E9\u00EA\u00EB\u0113\u0115\u0117\u0119\u011B",
        ['g'] = "\u011D\u011F\u0121\u0123",
        ['h'] = "\u0125",
        ['i'] = "\u00EC\u00ED\u00EE\u00EF\u0129\u012B\u012D\u012F",
        ['j'] = "\u0135",
        ['k'] = "\u0137",
        ['l'] = "\u013A\u013C\u013E",
        ['n'] = "\u00F1\u0144\u0146\u0148",
        ['o'] = "\u00F2\u00F3\u00F4\u00F5\u00F6\u014D\u014F\u0151",
        ['r'] = "\u0155\u0157\u0159",
        ['s'] = "\u015B\u015D\u015F\u0161\u0219",
        ['t'] = "\u0163\u0165\u021B",
        ['u'] = "\u00F9\u00FA\u00FB\u00FC\u0169\u016B\u016D\u016F\u0171\u0173",
        ['w'] = "\u0175",
        ['y'] = "\u00FD\u00FF\u0177",
        ['z'] = "\u017A\u017C\u017E",
    }.SelectMany(letter => letter.Value, (letter, accented) => (accented, letter.Key)).ToFrozenDictionary(p => p.accented, p => p.Key);

    /// <summary>The distinct words of <paramref name="texts"/>, in the order they first appear, common ones included.</summary>
    public static IReadOnlyList<string> Of(params IEnumerable<string?> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<string> words = [];
        foreach (string text in texts.Where(t => !string.IsNullOrEmpty(t))!)
        {
            string folded = Confusables.Skeleton(WithoutAccents(UnicodeNormaliser.Normalise(text).Normalised.ToLowerInvariant()));
            foreach (string word in SearchText.Words(folded).Select(Shorten))
            {
                if (seen.Add(word))
                {
                    words.Add(word);
                }
            }
        }

        return words;
    }

    /// <summary>True for a word that is indexed only when it is a whole symbol. A query of several words leaves it out and says so.</summary>
    public static bool IsCommon(string word) => Common.Contains(word);

    /// <summary>The index key of a word.</summary>
    public static string Key(string word) => $"{RulesVersion}:{word}";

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
