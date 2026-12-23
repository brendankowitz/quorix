// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Text;

/// <summary>Where a piece of text sits, which decides which rules apply to it.</summary>
public enum TextSlot
{
    /// <summary>Prose: summaries, bodies, claim text, critique claims, conditions, notes. No links of any kind.</summary>
    FreeText = 1,

    /// <summary>
    /// A non-URL evidence reference such as <c>sec:KO:10-K:FY2025</c> or a dataset hash. Hex digests
    /// are allowed (evidence is a reference and a hash); links are not (use a URL evidence item).
    /// </summary>
    EvidenceReference = 2,

    /// <summary>
    /// A token's contract address, already in its chain's exact format. The format is a long run of hexadecimal digits, so
    /// the encoded-blob rules for such runs do not apply; every other rule and the secret scanner do.
    /// </summary>
    TokenAddress = 3,
}
