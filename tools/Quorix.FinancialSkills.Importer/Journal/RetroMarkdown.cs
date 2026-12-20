// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Quorix.Domain.Nodes;

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>
/// Parses a retrospective written from financial-skills' <c>retro-report.md</c> template. Reads only what the
/// template fixes: the file name's date and subject, the <c>Predictions reviewed:</c> line, the decision and
/// outcome quality, answered bias-check lines, percentage attribution lines, and the <c>##</c> sections.
/// </summary>
public static partial class RetroMarkdown
{
    public static bool Parse(string file, string stem, string text, [NotNullWhen(true)] out JournalRetro? retro, [NotNullWhen(false)] out string? reason)
    {
        ArgumentNullException.ThrowIfNull(text);
        retro = null;
        Match name = FileName().Match(stem);
        if (!name.Success || !DateOnly.TryParseExact(name.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            reason = "Name the retrospective retros/<yyyy-mm-dd>-<ticker or portfolio>.md.";
            return false;
        }

        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        List<ImportWarning> warnings = [];
        ImmutableArray<string> predictions = [];
        string? reviewed = lines.FirstOrDefault(l => l.TrimStart().StartsWith("Predictions reviewed:", StringComparison.OrdinalIgnoreCase));
        if (reviewed is not null)
        {
            predictions = [.. PredictionId().Matches(reviewed).Select(m => m.Value).Distinct(StringComparer.Ordinal)];
        }

        ImmutableArray<RetroSection> sections = Sections(lines);
        RetroSection? bias = sections.FirstOrDefault(s => s.Heading.StartsWith("Bias check", StringComparison.OrdinalIgnoreCase));
        RetroSection? attribution = sections.FirstOrDefault(s => s.Heading.Contains("Attribution", StringComparison.OrdinalIgnoreCase));
        RetroSection? claims = sections.FirstOrDefault(s => s.Heading.Contains("Claims", StringComparison.OrdinalIgnoreCase));
        retro = new JournalRetro(
            file,
            stem,
            date,
            name.Groups["subject"].Value,
            predictions,
            QualityOf(DecisionQuality().Match(text)),
            QualityOf(OutcomeQuality().Match(text)),
            bias is null ? [] : BiasChecks(bias.Text),
            attribution is null ? [] : Attribution(file, attribution.Text, warnings),
            claims is null ? [] : ReviewedClaims(claims.Text),
            sections,
            [.. warnings]);
        reason = null;
        return true;
    }

    private static Quality? QualityOf(Match match) => !match.Success ? null : match.Groups["q"].Value.ToUpperInvariant() switch
    {
        "GOOD" => Quality.Good,
        "MIXED" => Quality.Mixed,
        _ => Quality.Poor,
    };

    /// <summary>The <c>##</c> sections in order. Text before the first is a section with an empty heading, without the <c>#</c> title line.</summary>
    private static ImmutableArray<RetroSection> Sections(string[] lines)
    {
        ImmutableArray<RetroSection>.Builder sections = ImmutableArray.CreateBuilder<RetroSection>();
        string heading = string.Empty;
        StringBuilder body = new();
        foreach (string line in lines)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Add();
                heading = line[3..].Trim();
                continue;
            }

            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                continue;
            }

            body.Append(line).Append('\n');
        }

        Add();
        return sections.ToImmutable();

        void Add()
        {
            string text = body.ToString().Trim();
            if (heading.Length > 0 || text.Length > 0)
            {
                sections.Add(new RetroSection(heading, text));
            }

            body.Clear();
        }
    }

    /// <summary>
    /// The first column of the Claims table: a claim id (<c>c2</c>), or a prediction id and claim id
    /// (<c>KO-2026-01-05-a1 c2</c>, with a space, <c>/</c> or <c>:</c>) when the retrospective reviews several.
    /// </summary>
    private static ImmutableArray<ReviewedClaim> ReviewedClaims(string section)
    {
        ImmutableArray<ReviewedClaim>.Builder claims = ImmutableArray.CreateBuilder<ReviewedClaim>();
        string[] rows = [.. section.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('|'))];
        for (int i = 0; i < rows.Length; i++)
        {
            // A rule row follows the header row; neither names a claim.
            if (TableRuleRow().IsMatch(rows[i]) || (i + 1 < rows.Length && TableRuleRow().IsMatch(rows[i + 1])))
            {
                continue;
            }

            string cell = rows[i].Trim('|').Split('|')[0].Trim().Trim('`').Trim();
            Match id = ClaimCell().Match(cell);
            if (id.Success)
            {
                claims.Add(new ReviewedClaim(id.Groups["prediction"].Success ? id.Groups["prediction"].Value : null, id.Groups["claim"].Value));
            }
        }

        return [.. claims.Distinct()];
    }

    [GeneratedRegex(@"^\|?\s*:?-{3,}")]
    private static partial Regex TableRuleRow();

    [GeneratedRegex(@"^(?:(?<prediction>[A-Za-z0-9][A-Za-z0-9.\-]*-\d{4}-\d{2}-\d{2}-[A-Za-z0-9]+)[\s/:]+)?(?<claim>[A-Za-z][A-Za-z0-9_\-]*(?:\[\d+\])?)$")]
    private static partial Regex ClaimCell();

    private static ImmutableArray<BiasCheck> BiasChecks(string section)
    {
        ImmutableArray<BiasCheck>.Builder checks = ImmutableArray.CreateBuilder<BiasCheck>();
        foreach (Match match in BiasLine().Matches(section))
        {
            string answer = match.Groups["answer"].Value.Trim();
            if (answer.Length == 0 || answer.StartsWith('<'))
            {
                continue;
            }

            BiasCheck check = match.Groups["bias"].Value.ToUpperInvariant() switch
            {
                "HINDSIGHT" => BiasCheck.Hindsight,
                "SURVIVORSHIP" => BiasCheck.Survivorship,
                "RECENCY" => BiasCheck.Recency,
                _ => BiasCheck.SampleSize,
            };
            if (!checks.Contains(check))
            {
                checks.Add(check);
            }
        }

        return checks.ToImmutable();
    }

    /// <summary>Lines such as <c>- Value gap closed: 40%</c>; a factor stated without a percentage stays in the body only.</summary>
    private static ImmutableArray<KeyValuePair<string, int>> Attribution(string file, string section, List<ImportWarning> warnings)
    {
        ImmutableArray<KeyValuePair<string, int>>.Builder shares = ImmutableArray.CreateBuilder<KeyValuePair<string, int>>();
        foreach (Match match in AttributionLine().Matches(section))
        {
            string factor = Slug(match.Groups["factor"].Value);
            decimal percent = decimal.Parse(match.Groups["pct"].Value, CultureInfo.InvariantCulture);
            if (factor.Length is 0 or > 40 || !char.IsAsciiLetterLower(factor[0]) || percent > 100 || shares.Any(s => s.Key == factor))
            {
                warnings.Add(new ImportWarning(file, "Attribution", "Not imported as an attribution share: a factor needs a short name and one percentage of at most 100; it stays in the body."));
                continue;
            }

            shares.Add(new(factor, (int)decimal.Round(percent * 100, MidpointRounding.ToEven)));
        }

        if (shares.Sum(s => s.Value) > 10_000)
        {
            warnings.Add(new ImportWarning(file, "Attribution", "Not imported as attribution shares: the percentages add up to more than 100; they stay in the body."));
            return [];
        }

        return shares.ToImmutable();
    }

    private static string Slug(string label)
    {
        StringBuilder slug = new();
        foreach (char c in label.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '_')
            {
                slug.Append('_');
            }
        }

        return slug.ToString().TrimEnd('_');
    }

    [GeneratedRegex(@"^(?<date>\d{4}-\d{2}-\d{2})-(?<subject>.+)$")]
    private static partial Regex FileName();

    /// <summary>A prediction id: <c>&lt;T&gt;-&lt;yyyy-mm-dd&gt;-&lt;id&gt;</c>.</summary>
    [GeneratedRegex(@"[A-Za-z0-9][A-Za-z0-9.\-]*-\d{4}-\d{2}-\d{2}-[A-Za-z0-9]+")]
    private static partial Regex PredictionId();

    [GeneratedRegex(@"Decision quality[^:\n]*:\s*\**\s*(?<q>good|mixed|poor)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DecisionQuality();

    [GeneratedRegex(@"Outcome quality[^:\n]*:\s*\**\s*(?<q>good|mixed|poor)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OutcomeQuality();

    [GeneratedRegex(@"^\s*-\s*(?<bias>Hindsight|Survivorship|Sample size|Recency)[^:\n]*:(?<answer>[^\n]*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex BiasLine();

    [GeneratedRegex(@"^\s*-\s*(?<factor>[^:\n]+):\s*(?<pct>\d{1,3}(?:\.\d+)?)\s*%", RegexOptions.Multiline)]
    private static partial Regex AttributionLine();
}
