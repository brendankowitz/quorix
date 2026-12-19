// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Units;

namespace Quorix.Domain.Nodes;

/// <summary>
/// One testable statement in a thesis: the atomic scoreable unit. Never changes once published; a
/// changed claim belongs to a new thesis version with a new claim ID. Its verdict is a separate,
/// server-set <see cref="Resolution.ClaimResolution"/>.
/// </summary>
/// <param name="Id">Claim ID.</param>
/// <param name="Kind">Claim, signpost or kill criterion.</param>
/// <param name="Metric">Metric name (see <see cref="ClaimMetrics"/>); <c>text</c> for a jury-decided claim.</param>
/// <param name="Op">Comparison; absent for text claims.</param>
/// <param name="Target">Target value in micro-units; absent for text claims.</param>
/// <param name="Test">Touch or at. Ignored for text claims.</param>
/// <param name="By">Deadline instant, inclusive. The wire value is a calendar date; the publish path maps it through the market resolver (that session's close for daily-close markets, the next 00:00 UTC for 24/7 markets) and stores the instant here.</param>
/// <param name="Probability">The author's stated probability that the claim comes true.</param>
/// <param name="Text">The claim in words; required for text claims, optional otherwise.</param>
public sealed record Claim(
    QxId Id,
    ClaimKind Kind,
    string Metric,
    ComparisonOp? Op,
    MetricValue? Target,
    ClaimTest Test,
    DateTimeOffset By,
    Probability Probability,
    string? Text)
{
    /// <summary>True for a claim decided by a jury rather than by data.</summary>
    public bool IsText => Metric == ClaimMetrics.Text;

    /// <summary>Checks the claim's shape and text length.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        v.Defined(Kind, "kind");
        v.Identifier(Metric, "metric");
        v.Defined(Test, "test");
        if (IsText)
        {
            v.Text(Text, "text", ContentLimits.ClaimTextMaxLength);
            v.Require(Op is null && Target is null, "op", "Leave op and target empty for a text claim; a jury decides it.");
        }
        else
        {
            v.Text(Text, "text", ContentLimits.ClaimTextMaxLength, required: false);
            v.Require(Op is not null, "op", "Set op to gt, ge, lt, le or eq for a metric claim.");
            v.Require(Target is not null, "target", "Set target to the value the metric is compared with.");
            if (Op is { } op)
            {
                v.Defined(op, "op");
            }
        }

        return v.Errors;
    }
}
