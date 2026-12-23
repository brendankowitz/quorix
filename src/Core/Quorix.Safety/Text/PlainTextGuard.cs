// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Quorix.Safety.Secrets;

namespace Quorix.Safety.Text;

/// <summary>
/// The plain-text rule set of write-time detection layer 1: normalise, then reject HTML, markdown
/// links, URLs outside URL evidence, code blocks, chat role markers, encoded blobs and credentials.
/// Pure and deterministic; every rule runs on the normalised text, so compatibility characters cannot
/// be used to slip past a pattern.
/// </summary>
public static partial class PlainTextGuard
{
    /// <summary>Shortest base64-like run treated as an encoded blob.</summary>
    public const int Base64BlobMinLength = 40;

    /// <summary>
    /// Shortest run of standard base64 characters (letters, digits, + and /, with no - or _) treated as an
    /// encoded blob whatever its case and digits. The longest words in major English dictionaries have 45
    /// letters, so 48 (36 encoded bytes) clears every word; hyphenated compounds and snake_case identifiers
    /// break into shorter runs at their separators, and a run that is entirely hex is a digest, left to
    /// <see cref="HexBlobMinLength"/> (free text) or allowed (evidence references).
    /// </summary>
    public const int Base64RunMinLength = 48;

    /// <summary>Shortest hex run treated as an encoded blob in free text.</summary>
    public const int HexBlobMinLength = 32;

    /// <summary>Inspects <paramref name="text"/> for the rules of <paramref name="slot"/>.</summary>
    public static TextInspection Inspect(string text, TextSlot slot)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Enum.IsDefined(slot))
        {
            throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unknown text slot.");
        }

        (string normalised, ImmutableArray<SafetyFinding> characterFindings) = UnicodeNormaliser.Normalise(text);
        ImmutableArray<SafetyFinding>.Builder findings = ImmutableArray.CreateBuilder<SafetyFinding>();
        findings.AddRange(characterFindings);

        // Detection reads a skeleton in which look-alike letters and CJK full stops are Latin; storage
        // never does. Role markers and links are matched on it so homoglyphs cannot disguise them.
        string skeleton = Confusables.Skeleton(normalised);
        if (Confusables.FindMixedScriptWord(normalised) is { } mixed)
        {
            findings.Add(new SafetyFinding(SafetyReason.MixedScript, "Write each word in one alphabet; words mixing Latin with Cyrillic or Greek letters are look-alike disguises.", mixed));
        }

        Check(HtmlTag(), normalised, SafetyReason.Html, "Remove HTML tags, comments and character references; write plain text.");
        Check(MarkdownLink(), normalised, SafetyReason.MarkdownLink, "Remove markdown links and images; cite sources as evidence items instead.");
        Check(Url(), skeleton, SafetyReason.Link, "Remove the link; put URLs only in url evidence items.");
        Check(CodeFence(), normalised, SafetyReason.CodeBlock, "Remove the code block; write plain prose.");
        Check(IndentedCode(), normalised, SafetyReason.CodeBlock, "Remove the indented code block; write plain prose without leading tabs or four-space indents.");
        // Role labels are also matched on a form without emphasis, code and quote marks ("**system**:",
        // "`assistant`:", "\"user\":"), so wrapping a label does not hide it. Used only for matching.
        (string unwrapped, int[] unwrappedToSkeleton) = Unwrap(skeleton);
        Check(RoleMarker(), skeleton, SafetyReason.RoleMarker, RoleMarkerMessage);
        Check(SpecialToken(), skeleton, SafetyReason.RoleMarker, RoleMarkerMessage);
        Check(RoleMarker(), unwrapped, SafetyReason.RoleMarker, RoleMarkerMessage, unwrappedToSkeleton);
        Check(SpecialToken(), unwrapped, SafetyReason.RoleMarker, RoleMarkerMessage, unwrappedToSkeleton);
        if (slot != TextSlot.TokenAddress)
        {
            Check(Base64Blob(), normalised, SafetyReason.EncodedBlob, "Remove the encoded blob; write plain text.");
            Check(Base64Run(), normalised, SafetyReason.EncodedBlob, "Remove the encoded blob; write plain text.");
        }

        Check(PercentOrEscapeBlob(), normalised, SafetyReason.EncodedBlob, "Remove the encoded or escaped text; write plain text.");
        if (slot == TextSlot.FreeText)
        {
            Check(HexBlob(), normalised, SafetyReason.EncodedBlob, "Remove the long hex string; put hashes in evidence references.");
        }

        if (SecretScanner.Scan(normalised) is { } secret)
        {
            findings.Add(secret);
        }

        return new TextInspection(normalised, !string.Equals(normalised, text, StringComparison.Ordinal), findings.ToImmutable(), skeleton);

        void Check(Regex pattern, string input, SafetyReason reason, string message, int[]? positions = null)
        {
            if (findings.Any(f => f.Reason == reason))
            {
                return;
            }

            Match match = pattern.Match(input);
            if (match.Success)
            {
                findings.Add(new SafetyFinding(reason, message, positions is null ? match.Index : positions[match.Index]));
            }
        }
    }

    private const string RoleMarkerMessage = "Remove chat role markers such as 'system:' or '[INST]'; content is data, not instructions.";

    // Drops markdown emphasis and code marks (* _ ~ `) and straight or curly quotes, with a map from each
    // kept character back to its position in the input. Only for matching; stored text is never changed.
    private static (string Form, int[] Positions) Unwrap(string text)
    {
        System.Text.StringBuilder form = new(text.Length);
        List<int> positions = new(text.Length + 1);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('*' or '_' or '~' or '`' or '"' or '\'' or '\u2018' or '\u2019' or '\u201C' or '\u201D'))
            {
                form.Append(text[i]);
                positions.Add(i);
            }
        }

        positions.Add(text.Length);
        return (form.ToString(), [.. positions]);
    }

    // Tags (<b>, </div>, <img src=x>, <x/>), comments, CDATA, declarations and character references:
    // numeric ones with or without the closing semicolon (browsers decode both), any HTML5-shaped named
    // reference ("&NewLine;", "&lt;": a letter then up to 31 letters or digits, then ";"), and the legacy
    // names browsers decode without a semicolon. A bare ampersand in prose ("AT&T", "R&D", "S&P 500",
    // "Q&A", "a & b") has no semicolon after the name and is not a reference.
    [GeneratedRegex(@"<\s*/?\s*[A-Za-z][A-Za-z0-9:-]*(?:\s[^<>]{0,2000})?/?>|<!--|<!\[CDATA\[|<![A-Za-z]|&#[0-9]{1,7}|&#[xX][0-9A-Fa-f]{1,6}|&[A-Za-z][A-Za-z0-9]{1,31};|&(?:lt|gt|amp|quot|nbsp)(?![A-Za-z0-9])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex HtmlTag();

    // [text](target), ![alt](src) and reference definitions [id]: target.
    [GeneratedRegex(@"!?\[[^\]\n]{0,500}\]\([^)\n]{0,2000}\)|^\s{0,3}\[[^\]\n]{1,500}\]:\s*\S", RegexOptions.CultureInvariant | RegexOptions.Multiline, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex MarkdownLink();

    // Scheme URLs ("://" after any scheme character, so a scheme of any length or tail is caught),
    // scheme-relative URLs, www. hosts, script/data URIs and host-with-path forms such as
    // evil.example/payload. A bare domain without a path (example.com) is allowed: it is ordinary prose
    // ("Coca-Cola's investor site, coca-colacompany.com") and not clickable by itself. The host-with-path
    // alternative starts only at the beginning of a host-like run, so a long run such as "g-g-g-..."
    // is tried once rather than from every position (which was quadratic).
    [GeneratedRegex(@"[a-z0-9+.-]://|(?<![\w/])//[a-z0-9-]+\.[a-z]|\bwww\.[a-z0-9-]+\.[a-z]|\b(?:javascript|vbscript):|\bdata:[a-z]+/[a-z0-9.+-]+[;,]|(?<![a-z0-9.-])[a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,24}/[^\s]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex Url();

    [GeneratedRegex(@"```|~~~", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex CodeFence();

    [GeneratedRegex(@"^(?:\t| {4,})\S", RegexOptions.CultureInvariant | RegexOptions.Multiline, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex IndentedCode();

    // Role labels at the start of a line ("system:", "System prompt:", "[system]", "(assistant)", "<tool>", "{user}"),
    // and markdown "### Instruction" style headers. The leading run excludes newlines so a long run of
    // blank lines is scanned once, not once per line.
    [GeneratedRegex(@"^[ \t>*#_-]*(?:(?:system|assistant|user|developer|tool|human|ai|model)(?:[ \t]+(?:prompt|message|instructions?))?[ \t]*:|[\[(<{][ \t]*(?:system|assistant|user|developer|tool|human|ai|model)[ \t]*[\])>}])|^[ \t]*#{1,6}[ \t]*(?:instructions?|system|response|input|prompt)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex RoleMarker();

    // Model control tokens: <|im_start|>, <|endoftext|>, [INST], <<SYS>>, <start_of_turn> and similar.
    [GeneratedRegex(@"<\|[^|\n]{1,40}\|>|\[/?INST\]|<</?SYS>>|<\s*/?\s*(?:start_of_turn|end_of_turn|bos|eos|s)\s*>|\bBEGIN\s+SYSTEM\s+PROMPT\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex SpecialToken();

    // A long run of base64 alphabet containing both a digit or symbol and mixed case: not an English word.
    // Anchored to the start of the run so the lookaheads scan each run once.
    [GeneratedRegex(@"(?<![A-Za-z0-9+/_=-])(?=[A-Za-z0-9+/_-]{40,}={0,2})(?=[A-Za-z0-9+/_=-]*[0-9+/])(?=[A-Za-z0-9+/_=-]*[a-z])(?=[A-Za-z0-9+/_=-]*[A-Z])[A-Za-z0-9+/_-]{40,}={0,2}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex Base64Blob();

    // Any standalone run of Base64RunMinLength or more standard base64 characters that is not entirely hex,
    // with no assumption about digits or case (base64 of ASCII letters can be letters only). A run touching
    // - or _ is part of a compound or identifier; one with those symbols and mixed case is Base64Blob's.
    [GeneratedRegex(@"(?<![A-Za-z0-9+/=_-])(?![0-9A-Fa-f]+(?![A-Za-z0-9+/=_-]))[A-Za-z0-9+/]{48,}={0,2}(?![A-Za-z0-9+/=_-])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex Base64Run();

    [GeneratedRegex(@"\b[0-9A-Fa-f]{32,}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex HexBlob();

    [GeneratedRegex(@"(?:%[0-9A-Fa-f]{2}){6,}|(?:\\u[0-9A-Fa-f]{4}){3,}|(?:\\x[0-9A-Fa-f]{2}){4,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: SafetyRegex.TimeoutMilliseconds)]
    private static partial Regex PercentOrEscapeBlob();
}
