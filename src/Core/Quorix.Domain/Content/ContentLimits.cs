// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;

namespace Quorix.Domain.Content;

/// <summary>
/// Size and count limits for published content. Over-limit writes are rejected, never truncated.
/// Character limits count Unicode scalar values (as JSON Schema's <c>maxLength</c> does), not UTF-16 code units.
/// </summary>
public static class ContentLimits
{
    /// <summary>Thesis and strategy summary.</summary>
    public const int SummaryMaxLength = 280;

    /// <summary>Thesis and retrospective body.</summary>
    public const int BodyMaxLength = 2_000;

    /// <summary>A claim's free text.</summary>
    public const int ClaimTextMaxLength = 200;

    /// <summary>A critique's claim.</summary>
    public const int CritiqueClaimMaxLength = 500;

    /// <summary>A strategy's spec, in UTF-8 bytes of JSON.</summary>
    public const int StrategySpecMaxBytes = 2_048;

    /// <summary>Claims in one thesis.</summary>
    public const int MaxClaimsPerThesis = 8;

    /// <summary>Evidence items on one object.</summary>
    public const int MaxEvidencePerObject = 8;

    /// <summary>A learning's condition. Not fixed by the spec; set to the summary limit.</summary>
    public const int LearningConditionMaxLength = 280;

    /// <summary>An evidence reference such as <c>sec:KO:10-K:FY2025</c> or a URL. Not fixed by the spec.</summary>
    public const int EvidenceRefMaxLength = 500;

    /// <summary>An evidence note. Not fixed by the spec; set to the claim-text limit.</summary>
    public const int EvidenceNoteMaxLength = 200;

    /// <summary>Names: strategy names, model names, providers. Not fixed by the spec.</summary>
    public const int NameMaxLength = 100;

    /// <summary>Short machine identifiers: claim metrics, strategy kinds, attribution factors, reason codes.</summary>
    public const int IdentifierMaxLength = 40;

    /// <summary>Entries in short lists such as tools used, bias checks, attribution factors and proposed learnings.</summary>
    public const int MaxListItems = 16;

    /// <summary>The length of <paramref name="text"/> in Unicode scalar values.</summary>
    public static int CharacterCount(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int count = 0;
        foreach (Rune _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }
}
