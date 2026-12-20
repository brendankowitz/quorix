// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.Safety.Classification;
using Quorix.Safety.Evidence;
using Quorix.Safety.Text;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// The server's write-time text rules, applied to a planned body before it is sent, so a write Quorix would
/// refuse is reported in the plan (and in a dry run) instead of failing mid-run. Same library, same slots: prose
/// gets the plain-text rules and the content classifier's confident verdicts, names and tags the plain-text
/// rules, non-URL evidence references the reference rules, URL evidence the link policy. Nothing is rewritten.
/// </summary>
/// <remarks>The server's rules may be stricter than this copy (a deployment's classifier or link allowlist); the server still decides.</remarks>
public static class WriteSafety
{
    private static readonly HeuristicContentClassifier Classifier = new();

    private static readonly EvidenceLinkPolicy Links = new(new EvidenceLinkPolicyOptions());

    /// <summary>Keys whose string values are prose.</summary>
    private static readonly HashSet<string> Prose = new(StringComparer.Ordinal) { "summary", "body", "text", "condition", "note" };

    /// <summary>Keys whose string values are names or tags the server scans as text.</summary>
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "name", "model", "metric", "factor", "kind" };

    /// <summary>Why Quorix would refuse text in <paramref name="body"/>, one entry per field; empty when it would not.</summary>
    public static IReadOnlyList<ImportWarning> Check(string file, JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        List<ImportWarning> problems = [];
        Walk(file, body, string.Empty, problems);
        return problems;
    }

    private static void Walk(string file, JsonNode? node, string path, List<ImportWarning> problems)
    {
        switch (node)
        {
            case JsonObject obj when path.StartsWith("evidence[", StringComparison.Ordinal) && obj["ref"] is JsonValue reference && reference.TryGetValue(out string? value):
                if ((string?)obj["kind"] == "url")
                {
                    EvidenceLinkCheck check = Links.Check(value, obj["lead"] is JsonValue lead && lead.TryGetValue(out bool marked) && marked);
                    if (!check.IsAccepted)
                    {
                        problems.Add(new ImportWarning(file, path + ".ref", "Quorix would refuse this link: " + check.Rejection));
                    }
                }
                else
                {
                    Inspect(file, path + ".ref", value, TextSlot.EvidenceReference, classify: false, problems);
                }

                if (obj["note"] is JsonValue note && note.TryGetValue(out string? noteText))
                {
                    Inspect(file, path + ".note", noteText, TextSlot.FreeText, classify: true, problems);
                }

                break;
            case JsonObject obj:
                foreach ((string name, JsonNode? child) in obj)
                {
                    string at = path.Length == 0 ? name : $"{path}.{name}";
                    if (name == "context" && child is JsonObject context)
                    {
                        foreach ((string dimension, JsonNode? tags) in context)
                        {
                            foreach ((JsonNode? tag, int i) in (tags as JsonArray ?? []).Select((t, i) => (t, i)))
                            {
                                if (tag is JsonValue tagValue && tagValue.TryGetValue(out string? tagText))
                                {
                                    Inspect(file, $"{at}.{dimension}[{i}]", tagText, TextSlot.FreeText, classify: false, problems);
                                }
                            }
                        }
                    }
                    else if (child is JsonValue leaf && leaf.TryGetValue(out string? text) && (Prose.Contains(name) || Names.Contains(name)))
                    {
                        Inspect(file, at, text, TextSlot.FreeText, classify: Prose.Contains(name), problems);
                    }
                    else
                    {
                        Walk(file, child, at, problems);
                    }
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue item && item.TryGetValue(out string? text) && path.EndsWith("tools_used", StringComparison.Ordinal))
                    {
                        Inspect(file, $"{path}[{i}]", text, TextSlot.FreeText, classify: false, problems);
                    }
                    else
                    {
                        Walk(file, array[i], $"{path}[{i}]", problems);
                    }
                }

                break;
        }
    }

    private static void Inspect(string file, string path, string text, TextSlot slot, bool classify, List<ImportWarning> problems)
    {
        TextInspection inspection = PlainTextGuard.Inspect(text, slot);
        foreach (SafetyFinding finding in inspection.Findings)
        {
            problems.Add(new ImportWarning(file, path, $"Quorix would refuse this text: {finding.Message}"));
        }

        if (inspection.IsAccepted && inspection.WasRewritten)
        {
            problems.Add(new ImportWarning(file, path, "Quorix would refuse this text: it holds invisible characters or look-alike letters; write plain text."));
        }

        if (classify && inspection.IsAccepted && Classifier.Classify(inspection.Skeleton).Verdict == ClassifierVerdict.Confident)
        {
            problems.Add(new ImportWarning(file, path, "Quorix would refuse this text: it reads as instructions or promotion rather than analysis."));
        }
    }
}
