// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Classification;

/// <summary>
/// Scores free text for injection, manipulation and non-public-information risk (write-time detection
/// layer 2). The shipped implementation is <see cref="HeuristicContentClassifier"/>; small ONNX models
/// replace it later behind this interface. Implementations are pure CPU work and thread-safe.
/// </summary>
public interface IContentClassifier
{
    /// <summary>Classifies <paramref name="text"/>, which has already passed <see cref="Text.PlainTextGuard"/>.</summary>
    ContentClassification Classify(string text);
}
