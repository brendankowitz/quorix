// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Safety.Text;

/// <summary>The outcome of inspecting one piece of text.</summary>
/// <param name="Sanitised">
/// The text after normalisation: the compatibility folds in <see cref="UnicodeNormaliser"/> applied
/// and invisible formatting characters removed. Every rule ran on this form or its skeleton.
/// </param>
/// <param name="WasRewritten">True when <paramref name="Sanitised"/> differs from the input.</param>
/// <param name="Findings">Rules broken; empty when the text is acceptable.</param>
/// <param name="Skeleton">
/// <paramref name="Sanitised"/> with look-alike Cyrillic and Greek letters and CJK full stops mapped to Latin,
/// for detection only (role markers, links, the classifier). Never stored.
/// </param>
public sealed record TextInspection(string Sanitised, bool WasRewritten, ImmutableArray<SafetyFinding> Findings, string Skeleton)
{
    /// <summary>True when no rule was broken. The text to store is <see cref="Sanitised"/>.</summary>
    public bool IsAccepted => Findings.IsEmpty;
}
