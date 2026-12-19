// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Safety.Classification;

/// <summary>A classifier's scores for one text, one per <see cref="ContentRisk"/>, each in [0, 1].</summary>
public sealed record ContentClassification(ImmutableDictionary<ContentRisk, double> Scores, ClassifierVerdict Verdict)
{
    /// <summary>The risk with the highest score, or null when every score is zero.</summary>
    public ContentRisk? TopRisk =>
        Scores.IsEmpty || Scores.Values.Max() <= 0 ? null : Scores.MaxBy(s => s.Value).Key;

    /// <summary>A clean result with every score zero.</summary>
    public static ContentClassification Clean { get; } =
        new(Enum.GetValues<ContentRisk>().ToImmutableDictionary(r => r, _ => 0.0), ClassifierVerdict.Clean);
}
