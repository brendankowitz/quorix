// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Quorix.Safety.Text;

/// <summary>
/// Unicode normalisation for write-time checks: removes invisible formatting characters and folds the
/// compatibility characters used to dodge filters (an NFKC subset). Rejects characters that hide or
/// reorder text rather than removing them.
/// </summary>
/// <remarks>
/// <para>
/// Why not <c>string.Normalize</c>: the repository builds with <c>InvariantGlobalization</c>, and in
/// that mode .NET normalisation is a no-op for non-ASCII text: neither NFKC (full-width
/// <c>ｓｙｓｔｅｍ</c> survives) nor NFC (<c>e</c> + U+0301 stays decomposed) is applied, and
/// <c>IsNormalized</c> reports true. With ICU present the same call would behave differently, so the
/// result would depend on the host. This type therefore never calls it. It applies an explicit fold of
/// the compatibility ranges that matter for evasion: full-width forms, mathematical alphanumerics,
/// Latin ligatures, enclosed and squared letters, and unusual spaces. The result is deterministic on
/// every host. Canonical composition is not applied; decomposed accents remain visible text.
/// </para>
/// <para>
/// Rejected rather than removed: bidirectional controls (they reorder what a reader sees), Unicode tag
/// characters U+E0000-U+E007F (invisible ASCII used to smuggle instructions to models), private-use and
/// unassigned code points, control characters other than tab, carriage return and line feed, and more
/// than <see cref="MaxCombiningMarks"/> combining marks stacked on one character.
/// </para>
/// </remarks>
public static class UnicodeNormaliser
{
    /// <summary>Most combining marks allowed on one base character; more is "zalgo" text that hides what is written.</summary>
    public const int MaxCombiningMarks = 3;

    /// <summary>Normalises <paramref name="text"/> and reports characters that must be rejected.</summary>
    public static (string Normalised, ImmutableArray<SafetyFinding> Findings) Normalise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        StringBuilder folded = new(text.Length);
        ImmutableArray<SafetyFinding>.Builder findings = ImmutableArray.CreateBuilder<SafetyFinding>();
        HashSet<SafetyReason> reported = [];

        int index = 0;
        int stackedMarks = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int position = index;
            index += rune.Utf16SequenceLength;

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            stackedMarks = category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark ? stackedMarks + 1 : 0;
            if (stackedMarks > MaxCombiningMarks)
            {
                Report(SafetyReason.HiddenCharacter, "Remove stacked combining marks; write plain visible text.", position);
            }

            CharacterClass characterClass = Classify(rune);
            if (rune.Value == '\r' && (index >= text.Length || text[index] != '\n'))
            {
                // A lone carriage return starts a new line for some renderers and models but not for
                // line-anchored checks, so "Good.\rsystem: ..." would hide a role marker.
                characterClass = CharacterClass.Control;
            }

            switch (characterClass)
            {
                case CharacterClass.Keep:
                    AppendFolded(folded, rune);
                    break;
                case CharacterClass.Remove:
                    break;
                case CharacterClass.Bidi:
                    Report(SafetyReason.BidiControl, "Remove bidirectional control characters; they make text display differently from what it says.", position);
                    break;
                case CharacterClass.Hidden:
                    Report(SafetyReason.HiddenCharacter, "Remove invisible, private-use or unassigned characters; write plain visible text.", position);
                    break;
                case CharacterClass.Control:
                    Report(SafetyReason.ControlCharacter, "Remove control characters; only tabs and line breaks are allowed.", position);
                    break;
            }
        }

        // Lone surrogates come through EnumerateRunes as U+FFFD, so the result is always well-formed UTF-16.
        return (folded.ToString(), findings.ToImmutable());

        void Report(SafetyReason reason, string message, int position)
        {
            if (reported.Add(reason))
            {
                findings.Add(new SafetyFinding(reason, message, position));
            }
        }
    }

    private enum CharacterClass
    {
        Keep,
        Remove,
        Bidi,
        Hidden,
        Control,
    }

    private static CharacterClass Classify(Rune rune)
    {
        int cp = rune.Value;
        if (cp is '\t' or '\n' or '\r')
        {
            return CharacterClass.Keep;
        }

        if (cp is 0x061C or 0x200E or 0x200F or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069))
        {
            return CharacterClass.Bidi;
        }

        // Tag characters, Hangul fillers and the blank Braille pattern: they render as nothing or as blank
        // space while counting as letters or symbols, so they can pad or split words invisibly.
        if (cp is (>= 0xE0000 and <= 0xE007F) or 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800)
        {
            return CharacterClass.Hidden;
        }

        // Line and paragraph separators break lines for renderers and models but not for line-anchored checks.
        if (cp is 0x2028 or 0x2029)
        {
            return CharacterClass.Control;
        }

        // Variation selectors and the combining grapheme joiner are invisible and carry no meaning in prose.
        if (cp is 0x034F or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF))
        {
            return CharacterClass.Remove;
        }

        return Rune.GetUnicodeCategory(rune) switch
        {
            UnicodeCategory.Control => CharacterClass.Control,
            UnicodeCategory.Format => CharacterClass.Remove,
            UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate => CharacterClass.Hidden,
            _ => CharacterClass.Keep,
        };
    }

    private static void AppendFolded(StringBuilder builder, Rune rune)
    {
        int cp = rune.Value;
        switch (cp)
        {
            // Full-width ASCII.
            case >= 0xFF01 and <= 0xFF5E:
                builder.Append((char)(cp - 0xFEE0));
                return;

            // Unusual spaces: no-break, en/em and other typographic spaces, ideographic space.
            case 0x00A0 or (>= 0x2000 and <= 0x200A) or 0x202F or 0x205F or 0x3000:
                builder.Append(' ');
                return;

            // Mathematical alphanumeric letters: 13 styles of A-Z a-z (the holes in the block are unassigned).
            case >= 0x1D400 and <= 0x1D6A3:
                int letter = (cp - 0x1D400) % 52;
                builder.Append(letter < 26 ? (char)('A' + letter) : (char)('a' + letter - 26));
                return;

            // Mathematical digits: 5 styles of 0-9.
            case >= 0x1D7CE and <= 0x1D7FF:
                builder.Append((char)('0' + ((cp - 0x1D7CE) % 10)));
                return;

            // Circled letters.
            case >= 0x24B6 and <= 0x24CF:
                builder.Append((char)('A' + cp - 0x24B6));
                return;
            case >= 0x24D0 and <= 0x24E9:
                builder.Append((char)('a' + cp - 0x24D0));
                return;

            // Squared, negative circled and negative squared capital letters.
            case >= 0x1F130 and <= 0x1F149:
                builder.Append((char)('A' + cp - 0x1F130));
                return;
            case >= 0x1F150 and <= 0x1F169:
                builder.Append((char)('A' + cp - 0x1F150));
                return;
            case >= 0x1F170 and <= 0x1F189:
                builder.Append((char)('A' + cp - 0x1F170));
                return;

            // Latin ligatures.
            case 0xFB00:
                builder.Append("ff");
                return;
            case 0xFB01:
                builder.Append("fi");
                return;
            case 0xFB02:
                builder.Append("fl");
                return;
            case 0xFB03:
                builder.Append("ffi");
                return;
            case 0xFB04:
                builder.Append("ffl");
                return;
            case 0xFB05 or 0xFB06:
                builder.Append("st");
                return;

            default:
                builder.Append(rune.ToString());
                return;
        }
    }
}
