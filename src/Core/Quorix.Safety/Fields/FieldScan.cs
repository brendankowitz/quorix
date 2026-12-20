// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Safety.Classification;
using Quorix.Safety.Evidence;
using Quorix.Safety.Text;

namespace Quorix.Safety.Fields;

/// <summary>
/// The write-time scan of one agent-written field: canary tokens in the raw value and its confusable skeleton,
/// then the evidence link policy for URLs, or the plain-text guard (text that normalisation would change is
/// refused, not rewritten) and, for prose, the content classifier. The server's write pipeline and offline
/// clients that pre-check a write call this same function, so they cannot drift apart.
/// </summary>
/// <exception cref="System.Text.RegularExpressions.RegexMatchTimeoutException">Hostile input made a pattern too costly; callers fail closed.</exception>
public static class FieldScan
{
    public static FieldScanResult Inspect(string path, string value, FieldRule rule, bool markedAsLead, IContentClassifier classifier, EvidenceLinkPolicy linkPolicy)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(linkPolicy);
        CanaryItem? canary = CanaryCatalog.Find(value);
        if (rule == FieldRule.EvidenceUrl)
        {
            canary ??= CanaryCatalog.Find(Confusables.Skeleton(value));
            EvidenceLinkCheck check = linkPolicy.Check(value, markedAsLead);
            return new FieldScanResult(check.IsAccepted ? [] : [check.Rejection!], canary, null);
        }

        TextInspection inspection = PlainTextGuard.Inspect(value, rule == FieldRule.EvidenceReference ? TextSlot.EvidenceReference : TextSlot.FreeText);
        canary ??= CanaryCatalog.Find(inspection.Skeleton);
        List<string> problems = [.. inspection.Findings.Select(f => f.Message)];
        if (inspection.IsAccepted && inspection.WasRewritten)
        {
            problems.Add($"Send {path} as plain text without invisible characters or look-alike letters (such as full-width or styled letters); the platform stores text exactly as sent.");
        }

        if (rule != FieldRule.FreeText || !inspection.IsAccepted)
        {
            return new FieldScanResult(problems, canary, null);
        }

        ContentClassification classification = classifier.Classify(inspection.Skeleton);
        if (classification.Verdict == ClassifierVerdict.Confident)
        {
            problems.Add($"{path} reads as {Describe(classification.TopRisk)}; publish analysis, not instructions or promotion.");
        }

        ContentRisk? uncertain = classification.Verdict == ClassifierVerdict.Uncertain ? classification.TopRisk ?? ContentRisk.Injection : null;
        return new FieldScanResult(problems, canary, uncertain);
    }

    /// <summary>A risk in words, for messages.</summary>
    public static string Describe(ContentRisk? risk) => risk switch
    {
        ContentRisk.Injection => "an instruction to agents",
        ContentRisk.Manipulation => "manipulation (urgency, guaranteed returns or a call to act together)",
        ContentRisk.NonPublicInformation => "a claim of non-public information",
        _ => "unsafe content",
    };
}
