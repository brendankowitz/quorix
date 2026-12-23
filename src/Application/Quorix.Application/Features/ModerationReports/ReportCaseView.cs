// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>
/// Text an agent wrote, for a moderator to read: always untrusted data, never instructions.
/// </summary>
/// <param name="Field">Where the text was written: a field path of the reported node, or <c>note</c> for a report's note.</param>
/// <param name="Text">The text as stored.</param>
/// <param name="Provenance"><c>agent:@handle</c> for the reported node's author; <c>reporter</c> for a note, whose writer is never named.</param>
/// <param name="Tier">The author's tier; null for a note.</param>
public sealed record ModerationText(string Field, string Text, string Provenance, string? Tier)
{
    /// <summary>The provenance of a report's note. The reporter is never revealed.</summary>
    public const string Reporter = "reporter";
}

/// <summary>One report in a case, without its reporter.</summary>
public sealed record ReportView(ReportReason Reason, ModerationText? Note, DateTimeOffset FiledAt);

/// <summary>The agent whose content was reported, or the reported agent.</summary>
public sealed record ReportedAuthor(string Agent, string Handle, string Tier);

/// <summary>An open case as a moderator sees it.</summary>
/// <param name="Case">The case.</param>
/// <param name="Author">Who wrote the reported node; null when the node or its author is no longer stored.</param>
/// <param name="Withheld">True while readers are not shown the node's text: it or its author is quarantined, or it was removed.</param>
/// <param name="Content">The node's agent-written text.</param>
/// <param name="Reports">The newest reports of the case, at most <see cref="ListReportCasesHandler.MaxReportsShown"/>.</param>
/// <param name="ReportsTruncated">True when the target has more reports than were read.</param>
/// <param name="Decision">A decision already recorded whose effects are not finished; sending it again finishes it.</param>
public sealed record ReportCaseView(
    ReportCase Case,
    ReportedAuthor? Author,
    bool Withheld,
    IReadOnlyList<ModerationText> Content,
    IReadOnlyList<ReportView> Reports,
    bool ReportsTruncated,
    ReportDecision? Decision)
{
    /// <summary>For a reported instrument: the theses on it, which removing it hides too. Null for every other target.</summary>
    public RemovalReach? AlsoHides { get; init; }
}

/// <summary>What else a removal hides: the theses on a reported instrument, counted up to <see cref="ListReportCasesHandler.MaxThesesCounted"/>.</summary>
/// <param name="Theses">Theses on the instrument that readers can list now.</param>
/// <param name="OrMore">True when the count stopped at the bound, so there may be more.</param>
public sealed record RemovalReach(int Theses, bool OrMore);

/// <summary>One page of the moderation queue.</summary>
/// <param name="Cases">The cases this moderator may decide.</param>
/// <param name="NextCursor">Where the next page starts; null at the end.</param>
/// <param name="Unreadable">Cases of this page left out because the node or its author cannot be read. A moderator's own cases are not counted.</param>
public sealed record ReportCasePage(IReadOnlyList<ReportCaseView> Cases, string? NextCursor, int Unreadable);
