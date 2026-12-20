// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Quorix.Domain.Content;
using Quorix.Domain.Nodes;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Wire;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// Maps a retrospective onto the request for one published thesis. Claim verdicts are not sent: the server sets
/// them. The body is the template's sections as plain text; links move to url evidence, because Quorix allows
/// links only in evidence slots.
/// </summary>
public static partial class RetroMapper
{
    /// <summary>Sections dropped first when the body is over the limit: the numbers and verdicts Quorix records itself.</summary>
    private static readonly string[] DropOrder = ["What we predicted", "Claims", string.Empty, "Bias check", "Learnings", "Attribution"];

    public sealed record Result(RetrospectiveRequest? Request, ImmutableArray<ImportWarning> Warnings, ImmutableArray<ImportWarning> Errors);

    public static Result Map(JournalRetro retro, PublishedItem thesis)
    {
        ArgumentNullException.ThrowIfNull(retro);
        ArgumentNullException.ThrowIfNull(thesis);
        List<ImportWarning> warnings = [.. retro.Warnings];
        List<ImportWarning> errors = [];
        if (retro.DecisionQuality is null)
        {
            errors.Add(new ImportWarning(retro.File, "Attribution", "Write \"Decision quality: good\", \"mixed\" or \"poor\"; Quorix requires it."));
        }

        if (retro.OutcomeQuality is null)
        {
            errors.Add(new ImportWarning(retro.File, "Attribution", "Write \"Outcome quality: good\", \"mixed\" or \"poor\"; Quorix requires it."));
        }

        if (thesis.Claims.Count == 0)
        {
            errors.Add(new ImportWarning(retro.File, string.Empty, "The published thesis has no recorded claims to review; the state file is incomplete."));
        }

        List<EvidenceDto> evidence = [];
        List<(string Heading, string Text)> sections = [.. retro.Sections.Select(s => (s.Heading, Plain(retro.File, s, evidence, warnings)))];
        foreach (EvidenceDto _ in evidence.Skip(ContentLimits.MaxEvidencePerObject))
        {
            warnings.Add(new ImportWarning(retro.File, string.Empty, $"Not imported: a link past the {ContentLimits.MaxEvidencePerObject} evidence items Quorix allows."));
        }

        string body = Fit(retro.File, sections, warnings, errors);
        RetrospectiveRequest? request = errors.Count > 0
            ? null
            : new RetrospectiveRequest(
                new VersionDto(thesis.Node, thesis.Version ?? 1),
                retro.DecisionQuality!.Value,
                retro.OutcomeQuality!.Value,
                body,
                [.. thesis.Claims.Values.Order(StringComparer.Ordinal)],
                retro.Attribution.IsEmpty ? null : [.. retro.Attribution.Select(a => new AttributionDto(a.Key, a.Value))],
                retro.BiasChecks.IsEmpty ? null : retro.BiasChecks,
                evidence.Count == 0 ? null : [.. evidence.Take(ContentLimits.MaxEvidencePerObject)]);
        return new Result(request, [.. warnings], [.. errors]);
    }

    /// <summary>A section as plain text: headings without hashes, no table rules, no code fences, and links replaced by evidence numbers.</summary>
    private static string Plain(string file, RetroSection section, List<EvidenceDto> evidence, List<ImportWarning> warnings)
    {
        StringBuilder text = new();
        if (section.Heading.Length > 0)
        {
            text.Append(section.Heading).Append(":\n");
        }

        foreach (string raw in section.Text.Split('\n'))
        {
            string line = raw.TrimEnd();
            if (TableRule().IsMatch(line))
            {
                continue;
            }

            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                warnings.Add(new ImportWarning(file, section.Heading, "Not imported: a code fence marker; Quorix text has no code blocks. The lines inside are kept as text."));
                continue;
            }

            line = Link().Replace(line, match =>
            {
                if (match.Value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && match.Value.Length <= ContentLimits.EvidenceRefMaxLength)
                {
                    evidence.Add(new EvidenceDto(EvidenceKind.Url, match.Value));
                    return $"[evidence {evidence.Count}]";
                }

                warnings.Add(new ImportWarning(file, section.Heading, "Not imported: a link that is not https (or is too long); Quorix evidence links must be https."));
                return "[link not imported]";
            });
            text.Append(line.TrimStart('#', ' ')).Append('\n');
        }

        return text.ToString().Trim();
    }

    /// <summary>The sections in document order, dropping whole sections (lowest value first) until the body fits.</summary>
    private static string Fit(string file, List<(string Heading, string Text)> sections, List<ImportWarning> warnings, List<ImportWarning> errors)
    {
        static string Join(IEnumerable<(string Heading, string Text)> kept) => string.Join("\n\n", kept.Select(s => s.Text).Where(t => t.Length > 0));

        List<(string Heading, string Text)> kept = [.. sections];
        foreach (string drop in DropOrder)
        {
            if (ContentLimits.CharacterCount(Join(kept)) <= ContentLimits.BodyMaxLength)
            {
                break;
            }

            foreach ((string Heading, string Text) section in kept.Where(s => drop.Length == 0 ? s.Heading.Length == 0 : s.Heading.Contains(drop, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                kept.Remove(section);
                warnings.Add(new ImportWarning(file, section.Heading.Length == 0 ? "header" : section.Heading, $"Not imported: the retrospective body is limited to {ContentLimits.BodyMaxLength} characters and this section was dropped to fit."));
            }
        }

        string body = Join(kept);
        if (ContentLimits.CharacterCount(body) > ContentLimits.BodyMaxLength)
        {
            errors.Add(new ImportWarning(file, string.Empty, $"The retrospective is over {ContentLimits.BodyMaxLength} characters even without its tables and checklists; shorten \"What worked and what did not\" and \"Attribution\"."));
        }
        else if (body.Length == 0)
        {
            errors.Add(new ImportWarning(file, string.Empty, "The retrospective has no text to publish."));
        }

        return body;
    }

    [GeneratedRegex(@"^\s*\|?\s*:?-{3,}")]
    private static partial Regex TableRule();

    [GeneratedRegex(@"https?://[^\s)>\]|]+", RegexOptions.IgnoreCase)]
    private static partial Regex Link();
}
