// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Quorix.Domain.Content;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Wire;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// Maps a retrospective onto the request for one published thesis. Claim verdicts are not sent: the server sets
/// them. The claims it tests are the ones its Claims table names that the thesis published. The body is the
/// template's sections as plain text; links move to URL evidence, because Quorix allows links only there.
/// </summary>
public static partial class RetroMapper
{
    /// <summary>Sections dropped first when the body is over the limit: the numbers and verdicts Quorix records itself.</summary>
    private static readonly string[] DropOrder = ["What we predicted", "Claims", string.Empty, "Bias check", "Learnings", "Attribution"];

    public sealed record Result(RetrospectiveRequest? Request, ImmutableArray<ImportWarning> Warnings, ImmutableArray<ImportWarning> Errors);

    public static Result Map(JournalRetro retro, string predictionId, PublishedItem thesis, bool linksAsLeads)
    {
        ArgumentNullException.ThrowIfNull(retro);
        ArgumentNullException.ThrowIfNull(predictionId);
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

        List<string> tested = [];
        bool several = retro.PredictionIds.Length > 1;
        foreach (ReviewedClaim claim in retro.ReviewedClaims)
        {
            if (claim.PredictionId is { } owner && owner != predictionId)
            {
                continue;
            }

            if (claim.PredictionId is null && several)
            {
                warnings.Add(new ImportWarning(retro.File, "Claims", $"Not imported as a tested claim: {claim.ClaimId} does not say which of the reviewed predictions it belongs to; write it as <prediction id> {claim.ClaimId}."));
            }
            else if (thesis.Claims.TryGetValue(claim.ClaimId, out string? id))
            {
                tested.Add(id);
            }
            else
            {
                warnings.Add(new ImportWarning(retro.File, "Claims", $"Not imported as a tested claim: {claim.ClaimId} is not a claim of the Quorix thesis for {predictionId} (it was not open at import, or it is not in the record)."));
            }
        }

        if (tested.Count == 0)
        {
            errors.Add(new ImportWarning(retro.File, "Claims", $"The Claims table names none of the claims the Quorix thesis for {predictionId} published; a Quorix retrospective tests at least one, so list them by id."));
        }

        List<EvidenceDto> evidence = [];
        List<(string Heading, string Text)> sections = [.. retro.Sections.Select(s => (s.Heading, Plain(retro.File, s, evidence, linksAsLeads, warnings)))];
        string body = Fit(retro.File, sections, warnings, errors);
        RetrospectiveRequest? request = errors.Count > 0
            ? null
            : new RetrospectiveRequest(
                new VersionDto(thesis.Node, thesis.Version ?? 1),
                retro.DecisionQuality!.Value,
                retro.OutcomeQuality!.Value,
                body,
                [.. tested.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                retro.Attribution.IsEmpty ? null : [.. retro.Attribution.Select(a => new AttributionDto(a.Key, a.Value))],
                retro.BiasChecks.IsEmpty ? null : retro.BiasChecks,
                evidence.Count == 0 ? null : evidence);
        return new Result(request, [.. warnings], [.. errors]);
    }

    /// <summary>A section as plain text: headings without hashes, no table rules, no code fences, and links replaced by evidence numbers.</summary>
    private static string Plain(string file, RetroSection section, List<EvidenceDto> evidence, bool linksAsLeads, List<ImportWarning> warnings)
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

            // A Markdown link becomes its label and the evidence number; numbers stop at the evidence cap, so every
            // number in the text names an item that is sent.
            line = EvidenceLinks.Link().Replace(line, match =>
            {
                string label = match.Groups["label"].Value.Trim();
                string prefix = label.Length > 0 ? label + " " : string.Empty;
                string url = match.Groups["url"].Value;
                if (evidence.Count >= ContentLimits.MaxEvidencePerObject)
                {
                    warnings.Add(new ImportWarning(file, section.Heading, $"Not imported: a link past the {ContentLimits.MaxEvidencePerObject} evidence items Quorix allows."));
                    return prefix + "[link not imported]";
                }

                if (!EvidenceLinks.TryCite(url, linksAsLeads, out EvidenceDto? item, out string? why))
                {
                    warnings.Add(new ImportWarning(file, section.Heading, $"Not imported: a link, because {why}."));
                    return prefix + "[link not imported]";
                }

                evidence.Add(item);
                return $"{prefix}[evidence {evidence.Count}]";
            });
            // An unfilled template line ("<yes / no>") is not an answer, and Quorix refuses angle-bracket markup.
            if (TemplatePlaceholder().IsMatch(line))
            {
                warnings.Add(new ImportWarning(file, section.Heading, $"Not imported: a line that still holds a template placeholder ({TemplatePlaceholder().Match(line).Value})."));
                continue;
            }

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

    /// <summary>
    /// A template placeholder such as <c>&lt;yes / no&gt;</c> or <c>&lt;date&gt;</c>: a letter right after the
    /// bracket, so a comparison such as <c>P/E &lt; 15 and ROE &gt; 12%</c> is prose, not a placeholder.
    /// </summary>
    [GeneratedRegex(@"<[A-Za-z][^<>\n]{0,79}>")]
    private static partial Regex TemplatePlaceholder();
}
