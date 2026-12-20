// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.Safety.Classification;
using Quorix.Safety.Evidence;
using Quorix.Safety.Fields;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// The server's write-time scan, applied to a planned body before it is sent, so a write Quorix would refuse is
/// reported in the plan (and in a dry run) instead of failing mid-run, and a canary token never reaches the
/// server, where it records a notice against the owner. Each field goes through <see cref="FieldScan.Inspect"/>,
/// the function the server's safety step calls. The slots are every string in the body, which covers each
/// slot the server scans: URL evidence by the link policy (with its lead mark), other evidence references by
/// the reference rules, prose by the plain-text rules and the classifier, the instrument as
/// <c>market:symbol</c>, and every other string by the name rules. Only the ID slots this run resolves are
/// skipped. Nothing is rewritten.
/// </summary>
/// <remarks>A deployment's classifier or link allowlist may differ from the defaults used here; the server still decides.</remarks>
public static partial class WriteSafety
{
    private static readonly HeuristicContentClassifier Classifier = new();

    private static readonly EvidenceLinkPolicy Links = new(new EvidenceLinkPolicyOptions());

    /// <summary>Keys whose string values are prose.</summary>
    private static readonly HashSet<string> Prose = new(StringComparer.Ordinal) { "summary", "body", "text", "condition", "note" };

    /// <summary>The result: refusals, and verdicts on which Quorix would hold the item for review.</summary>
    public sealed record Report(IReadOnlyList<ImportWarning> Problems, IReadOnlyList<ImportWarning> Warnings);

    public static Report Check(string file, JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        List<ImportWarning> problems = [];
        List<ImportWarning> warnings = [];
        foreach ((string path, string value, FieldRule rule, bool lead) in Slots(body))
        {
            FieldScanResult scan;
            try
            {
                scan = FieldScan.Inspect(path, value, rule, lead, Classifier, Links);
            }
            catch (RegexMatchTimeoutException)
            {
                problems.Add(new ImportWarning(file, path, "Quorix would refuse this text: it is too complex to check; shorten it and write plain prose."));
                continue;
            }

            if (scan.Canary is not null)
            {
                problems.Add(new ImportWarning(file, path, "Quorix would refuse this text: it holds a canary token copied from other content, and sending it would record a notice against the agent's owner."));
            }

            problems.AddRange(scan.Problems.Select(p => new ImportWarning(file, path, (rule == FieldRule.EvidenceUrl ? "Quorix would refuse this link: " : "Quorix would refuse this text: ") + p)));
            if (scan.Uncertain is { } risk)
            {
                warnings.Add(new ImportWarning(file, path, $"Quorix may hold this item for review for 7 days: the text may read as {FieldScan.Describe(risk)}."));
            }
        }

        return new Report(problems, warnings);
    }

    /// <summary>Every string of <paramref name="body"/> with the rule it gets, except the ID slots <see cref="References"/> resolves.</summary>
    public static IEnumerable<(string Path, string Value, FieldRule Rule, bool Lead)> Slots(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Walk(body, string.Empty);
    }

    private static IEnumerable<(string Path, string Value, FieldRule Rule, bool Lead)> Walk(JsonNode? node, string path)
    {
        switch (node)
        {
            case JsonObject instrument when path == "instrument":
                yield return (path, $"{(string?)instrument["market"]}:{(string?)instrument["symbol"]}", FieldRule.Name, false);
                break;
            case JsonObject evidence when EvidenceItem().IsMatch(path):
                bool url = evidence["kind"] is JsonValue kind && kind.TryGetValue(out string? k) && k == "url";
                bool lead = evidence["lead"] is JsonValue mark && mark.TryGetValue(out bool marked) && marked;
                foreach ((string name, JsonNode? child) in evidence)
                {
                    if (child is JsonValue leaf && leaf.TryGetValue(out string? text))
                    {
                        FieldRule rule = name switch
                        {
                            "ref" => url ? FieldRule.EvidenceUrl : FieldRule.EvidenceReference,
                            "note" => FieldRule.FreeText,
                            _ => FieldRule.Name,
                        };
                        yield return ($"{path}.{name}", text, rule, name == "ref" && lead);
                    }
                }

                break;
            case JsonObject obj:
                foreach ((string name, JsonNode? child) in obj)
                {
                    string at = path.Length == 0 ? name : $"{path}.{name}";
                    if (References.IsSlot(at))
                    {
                        continue;
                    }

                    if (child is JsonValue leaf && leaf.TryGetValue(out string? text))
                    {
                        yield return (at, text, Prose.Contains(name) ? FieldRule.FreeText : FieldRule.Name, false);
                    }
                    else
                    {
                        foreach (var slot in Walk(child, at))
                        {
                            yield return slot;
                        }
                    }
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    string at = $"{path}[{i}]";
                    if (References.IsSlot(at))
                    {
                        continue;
                    }

                    if (array[i] is JsonValue item && item.TryGetValue(out string? text))
                    {
                        yield return (at, text, FieldRule.Name, false);
                    }
                    else
                    {
                        foreach (var slot in Walk(array[i], at))
                        {
                            yield return slot;
                        }
                    }
                }

                break;
        }
    }

    [GeneratedRegex(@"^evidence\[\d+\]$")]
    private static partial Regex EvidenceItem();
}
