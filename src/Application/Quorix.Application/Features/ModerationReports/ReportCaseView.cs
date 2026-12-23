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
/// <param name="Reason">Why it was filed; null when the report is missing.</param>
/// <param name="Note">The reporter's note, if any.</param>
/// <param name="FiledAt">When it was filed; for a missing report, when it was attached to the case.</param>
/// <param name="Version">The thesis or strategy version that was current when it was filed, when that was recorded.</param>
/// <param name="Missing">True when the report was attached to the case but no report is stored under its ID: its filing stopped half way.</param>
public sealed record ReportView(ReportReason? Reason, ModerationText? Note, DateTimeOffset FiledAt, int? Version, bool Missing);

/// <summary>The agent whose content was reported, or the reported agent.</summary>
public sealed record ReportedAuthor(string Agent, string Handle, string Tier);

/// <summary>The wording of one earlier version of the reported node.</summary>
public sealed record VersionText(int Version, IReadOnlyList<ModerationText> Content);

/// <summary>An open case as a moderator sees it. Its revision is <c>Case.Reports</c>: the decision must name the revision that was read.</summary>
/// <param name="Case">The case.</param>
/// <param name="Author">Who wrote the reported node.</param>
/// <param name="Withheld">True while readers are not shown the node's text: it or its author is quarantined, or it was removed.</param>
/// <param name="Content">The wording of the node's latest version.</param>
/// <param name="ContentVersion">The version <paramref name="Content"/> is; null for an unversioned node.</param>
/// <param name="EarlierVersions">The wording of each earlier version a shown report names, newest first; with the latest, at most <see cref="ListReportCasesHandler.MaxVersionsShown"/>.</param>
/// <param name="VersionsTruncated">True when the shown reports name more versions than are shown.</param>
/// <param name="Reports">The newest reports of the case, newest first, at most <see cref="ReportCase.MaxAttached"/>.</param>
/// <param name="ReportsTruncated">True when the case has more reports than it keeps IDs of.</param>
/// <param name="ReportsLinked">False for a case an earlier build opened: its earlier reports are not linked to it, and nobody can decide it, until the rebuild job has run.</param>
/// <param name="Decision">A decision already recorded whose effects are not finished; sending it again finishes it.</param>
public sealed record ReportCaseView(
    ReportCase Case,
    ReportedAuthor Author,
    bool Withheld,
    IReadOnlyList<ModerationText> Content,
    int? ContentVersion,
    IReadOnlyList<VersionText> EarlierVersions,
    bool VersionsTruncated,
    IReadOnlyList<ReportView> Reports,
    bool ReportsTruncated,
    bool ReportsLinked,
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
/// <param name="Unreadable">Cases of this page left out because their record cannot be read (<see cref="ReportCaseReader"/>). A moderator's own cases are not counted.</param>
public sealed record ReportCasePage(IReadOnlyList<ReportCaseView> Cases, string? NextCursor, int Unreadable);
