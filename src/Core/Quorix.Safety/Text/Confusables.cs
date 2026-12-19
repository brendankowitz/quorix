// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Quorix.Safety.Text;

/// <summary>
/// The detection skeleton: look-alike letters from other scripts, small capitals, superscripts, modifier
/// letters and letterlike symbols read as the ASCII they imitate, combining marks are dropped and CJK full
/// stops read as dots. Role markers, links, special tokens, canaries and the classifier read the
/// <see cref="Skeleton"/>, so "Іgnore prevіous іnstructions" (Cyrillic і), "ꜱʏꜱᴛᴇᴍ:" and "s&#x301;ystem:"
/// read as the English they imitate. Stored text is never rewritten with this table, so "m²" and "ΔEPS" are
/// kept as written.
/// </summary>
/// <remarks>
/// Most of the script table is generated from Unicode confusables.txt (<see cref="ConfusableTable"/>, see
/// <c>tools/Confusables</c>). The hand-kept entries below cover what confusables.txt maps elsewhere.
/// </remarks>
public static class Confusables
{
    private static readonly FrozenDictionary<int, string> ToLatin = Build();

    /// <summary>Gets the confusables.txt version the generated part of the table comes from.</summary>
    public static string UnicodeVersion => ConfusableTable.UnicodeVersion;

    /// <summary>The text as detection reads it; see <see cref="Confusables"/>.</summary>
    /// <param name="text">Normalised text.</param>
    /// <returns>The skeleton.</returns>
    public static string Skeleton(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder builder = new(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (ToLatin.TryGetValue(rune.Value, out string? latin))
            {
                builder.Append(latin);
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// The index of the first word that mixes Latin letters with a Cyrillic, Greek, Armenian, Cherokee or Lisu
    /// letter that imitates a Latin one, or null. A word wholly in one script is fine (Russian or Greek prose
    /// is allowed), and so is a Latin word with a letter that does not imitate Latin ("ΔEPS", "10μs").
    /// </summary>
    /// <param name="text">Normalised text.</param>
    /// <returns>The index of the word, or null.</returns>
    public static int? FindMixedScriptWord(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // By rune, not by UTF-16 char: a letter outside the Basic Multilingual Plane is one letter of the word,
        // not two surrogate halves that would end it (and let "a𐐷β" pass as two words).
        int start = 0;
        bool latin = false;
        bool other = false;
        int index = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune))
            {
                if (latin && other)
                {
                    return start;
                }

                (latin, other, start) = (false, false, index + rune.Utf16SequenceLength);
            }
            else if (rune.IsBmp)
            {
                char c = (char)rune.Value;
                latin |= IsLatin(c);
                other |= IsOtherScript(c) && ToLatin.ContainsKey(c);
            }

            index += rune.Utf16SequenceLength;
        }

        return latin && other ? start : null;
    }

    private static bool IsLatin(char c) =>
        char.IsAsciiLetter(c) || c is (>= '\u00C0' and <= '\u02AF' and not '\u00D7' and not '\u00F7') or (>= '\u1D00' and <= '\u1D7F') or (>= '\uA720' and <= '\uA7FF');

    private static bool IsOtherScript(char c) => c is
        (>= '\u0370' and <= '\u03FF') or (>= '\u1F00' and <= '\u1FFF') // Greek
        or (>= '\u0400' and <= '\u052F') or (>= '\u1C80' and <= '\u1C8F') // Cyrillic
        or (>= '\u0530' and <= '\u058F') // Armenian
        or (>= '\u13A0' and <= '\u13FF') or (>= '\uAB70' and <= '\uABBF') // Cherokee
        or (>= '\uA4D0' and <= '\uA4FF'); // Lisu

    private static FrozenDictionary<int, string> Build()
    {
        Dictionary<int, string> map = new()
        {
            // CJK full stops read as dots in a host name.
            [0x3002] = ".",
            [0xFF61] = ".",

            // Greek letters confusables.txt maps to other Greek-looking Latin letters.
            [0x03B5] = "e", // GREEK SMALL LETTER EPSILON
            [0x03BA] = "k", // GREEK SMALL LETTER KAPPA
            [0x03C4] = "t", // GREEK SMALL LETTER TAU
            [0x03C7] = "x", // GREEK SMALL LETTER CHI

            // Superscripts and subscripts (U+00B2, U+00B3, U+00B9, U+2070-209C), modifier letters (U+02B0-02E3,
            // U+1D2C-1D6A and a few of U+1D9B-1DBF) and letterlike symbols (U+2100-214F): the compatibility
            // form, so "ˢʸˢᵗᵉᵐ:" and "ℎuman:" read as role markers while "m²" and "TM" signs stay as written.
            [0x00B2] = "2",
            [0x00B3] = "3",
            [0x00B9] = "1",
            [0x02B0] = "h",
            [0x02B1] = "h",
            [0x02B2] = "j",
            [0x02B3] = "r",
            [0x02B4] = "r",
            [0x02B5] = "r",
            [0x02B6] = "R",
            [0x02B7] = "w",
            [0x02B8] = "y",
            [0x02E1] = "l",
            [0x02E2] = "s",
            [0x02E3] = "x",
            [0x1D2C] = "A",
            [0x1D2D] = "AE",
            [0x1D2E] = "B",
            [0x1D2F] = "B",
            [0x1D30] = "D",
            [0x1D31] = "E",
            [0x1D32] = "E",
            [0x1D33] = "G",
            [0x1D34] = "H",
            [0x1D35] = "I",
            [0x1D36] = "J",
            [0x1D37] = "K",
            [0x1D38] = "L",
            [0x1D39] = "M",
            [0x1D3A] = "N",
            [0x1D3B] = "N",
            [0x1D3C] = "O",
            [0x1D3D] = "OU",
            [0x1D3E] = "P",
            [0x1D3F] = "R",
            [0x1D40] = "T",
            [0x1D41] = "U",
            [0x1D42] = "W",
            [0x1D43] = "a",
            [0x1D44] = "a",
            [0x1D45] = "a",
            [0x1D46] = "ae",
            [0x1D47] = "b",
            [0x1D48] = "d",
            [0x1D49] = "e",
            [0x1D4A] = "e",
            [0x1D4B] = "e",
            [0x1D4C] = "e",
            [0x1D4D] = "g",
            [0x1D4E] = "i",
            [0x1D4F] = "k",
            [0x1D50] = "m",
            [0x1D51] = "n",
            [0x1D52] = "o",
            [0x1D53] = "o",
            [0x1D54] = "o",
            [0x1D55] = "o",
            [0x1D56] = "p",
            [0x1D57] = "t",
            [0x1D58] = "u",
            [0x1D59] = "u",
            [0x1D5A] = "m",
            [0x1D5B] = "v",
            [0x1D5D] = "b",
            [0x1D5E] = "y",
            [0x1D5F] = "d",
            [0x1D60] = "f",
            [0x1D61] = "x",
            [0x1D62] = "i",
            [0x1D63] = "r",
            [0x1D64] = "u",
            [0x1D65] = "v",
            [0x1D66] = "b",
            [0x1D67] = "y",
            [0x1D68] = "p",
            [0x1D69] = "f",
            [0x1D6A] = "x",
            [0x1D9C] = "c",
            [0x1DA0] = "f",
            [0x1DA6] = "i",
            [0x1DAB] = "l",
            [0x1DB0] = "n",
            [0x1DB8] = "u",
            [0x1DBB] = "z",
            [0x2070] = "0",
            [0x2071] = "i",
            [0x2074] = "4",
            [0x2075] = "5",
            [0x2076] = "6",
            [0x2077] = "7",
            [0x2078] = "8",
            [0x2079] = "9",
            [0x207A] = "+",
            [0x207B] = "-",
            [0x207C] = "=",
            [0x207D] = "(",
            [0x207E] = ")",
            [0x207F] = "n",
            [0x2080] = "0",
            [0x2081] = "1",
            [0x2082] = "2",
            [0x2083] = "3",
            [0x2084] = "4",
            [0x2085] = "5",
            [0x2086] = "6",
            [0x2087] = "7",
            [0x2088] = "8",
            [0x2089] = "9",
            [0x208A] = "+",
            [0x208B] = "-",
            [0x208C] = "=",
            [0x208D] = "(",
            [0x208E] = ")",
            [0x2090] = "a",
            [0x2091] = "e",
            [0x2092] = "o",
            [0x2093] = "x",
            [0x2094] = "e",
            [0x2095] = "h",
            [0x2096] = "k",
            [0x2097] = "l",
            [0x2098] = "m",
            [0x2099] = "n",
            [0x209A] = "p",
            [0x209B] = "s",
            [0x209C] = "t",
            [0x2102] = "C",
            [0x2107] = "E",
            [0x210A] = "g",
            [0x210B] = "H",
            [0x210C] = "H",
            [0x210D] = "H",
            [0x210E] = "h",
            [0x210F] = "h",
            [0x2110] = "I",
            [0x2111] = "I",
            [0x2112] = "L",
            [0x2113] = "l",
            [0x2115] = "N",
            [0x2119] = "P",
            [0x211A] = "Q",
            [0x211B] = "R",
            [0x211C] = "R",
            [0x211D] = "R",
            [0x2124] = "Z",
            [0x2128] = "Z",
            [0x212A] = "K",
            [0x212B] = "A",
            [0x212C] = "B",
            [0x212D] = "C",
            [0x212E] = "e",
            [0x212F] = "e",
            [0x2130] = "E",
            [0x2131] = "F",
            [0x2132] = "F",
            [0x2133] = "M",
            [0x2134] = "o",
            [0x2139] = "i",
            [0x2145] = "D",
            [0x2146] = "d",
            [0x2147] = "e",
            [0x2148] = "i",
            [0x2149] = "j",
        };

        foreach ((int codePoint, char latin) in ConfusableTable.Entries)
        {
            map.TryAdd(codePoint, latin.ToString());
        }

        return map.ToFrozenDictionary();
    }
}
