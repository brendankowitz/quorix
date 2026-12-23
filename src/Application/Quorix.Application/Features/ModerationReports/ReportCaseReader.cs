// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.Jobs;
using Quorix.Application.Reads;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>What a moderator may do with a reported node.</summary>
public enum CaseAccess
{
    /// <summary>The record was read and is not the moderator's own.</summary>
    Readable = 1,

    /// <summary>It is the moderator's own: it reads as missing to them, and nothing says it exists.</summary>
    Own = 2,

    /// <summary>The record cannot be read, so whose it is or what it says cannot be told: no moderator sees or decides it.</summary>
    Unreadable = 3,
}

/// <summary>One report attached to a case: its number in the case, and the stored report, or null when none is stored under its ID.</summary>
public sealed record AttachedRead(AttachedReport Attached, int Number, ContentReport? Report);

/// <summary>Everything read about a reported node for a moderator who may decide it.</summary>
/// <param name="Snapshot">The node, at its latest version.</param>
/// <param name="Author">The author's standing, read as the queue reads it.</param>
/// <param name="LatestVersion">The latest version of a thesis or strategy; null for an unversioned node.</param>
/// <param name="Versions">The earlier versions that were read, by number.</param>
/// <param name="Reports">The case's kept reports, oldest first.</param>
/// <param name="Withheld">True while readers are not shown the node's text: it or its author is quarantined, or it was removed.</param>
public sealed record CaseFile(NodeSnapshot Snapshot, PublicAuthor Author, int? LatestVersion, IReadOnlyDictionary<int, object> Versions, IReadOnlyList<AttachedRead> Reports, bool Withheld);

/// <summary>The outcome of <see cref="ReportCaseReader.ReadAsync"/>.</summary>
/// <param name="Access">What the moderator may do.</param>
/// <param name="Failure">For <see cref="CaseAccess.Unreadable"/>: what failed, as a type or a fixed word, never stored text.</param>
/// <param name="File">For <see cref="CaseAccess.Readable"/>: what was read.</param>
public sealed record CaseReading(CaseAccess Access, string? Failure, CaseFile? File)
{
    internal static CaseReading Own { get; } = new(CaseAccess.Own, null, null);

    internal static CaseReading Unreadable(string failure) => new(CaseAccess.Unreadable, failure, null);
}

/// <summary>
/// The one definition, for the queue and for a decision, of whether a reported node can be read and whether it is the
/// moderator's own.
/// </summary>
/// <remarks>
/// <para>Own: content filed under the moderator's account in the latest version, in version 1, in any version a
/// report of the case names or a decision judged, or in the newest versions, up to <see cref="MaxVersionReads"/> version reads; or the
/// moderator's account owns the author now. Ownership known to be the moderator's is answered first, so nothing
/// (a count, a log line, a different refusal) tells them the case exists.</para>
/// <para>Unreadable: the node, its enforcement history, a version that was looked at, the author's agent row, an attached report's row or
/// the author's standing (<see cref="ReadVisibility.AuthorForModeratorAsync"/>, the bounded read of
/// <see cref="Standing.StandingReader"/>) is missing or fails on its own data (<see cref="IsRecordFailure"/>). A
/// storage fault and a cancellation are not the record's: they propagate.</para>
/// </remarks>
public sealed class ReportCaseReader(
    NodeReader nodes,
    IAgentStore agents,
    IThesisStore theses,
    IStrategyStore strategies,
    IReportStore reports,
    ReadVisibility visibility)
{
    /// <summary>
    /// The most versions of one node that are read to tell whose it is. Every version that must be checked always fits:
    /// the latest, version 1, the one a recorded decision judged, and one for each report a case keeps.
    /// </summary>
    public const int MaxVersionReads = ReportCase.MaxAttached + 3;

    /// <summary>True when <paramref name="exception"/> is a failure of the stored record itself, not of storage or the request.</summary>
    public static bool IsRecordFailure(Exception exception, CancellationToken cancellationToken) => JobFailures.IsItemFailure(exception, cancellationToken);

    /// <summary>Reads <paramref name="target"/> for <paramref name="moderatorId"/>; <paramref name="open"/> is its open case when its reports are wanted, <paramref name="judged"/> the version a recorded decision is about.</summary>
    public async Task<CaseReading> ReadAsync(QxId moderatorId, NodeRef target, ReportCase? open, int? judged, CancellationToken cancellationToken)
    {
        try
        {
            if (await nodes.GetAsync(target, cancellationToken) is not { } snapshot)
            {
                return CaseReading.Unreadable("NodeNotStored");
            }

            // Known to be theirs from the node alone, so it is never reported to them as unreadable.
            if (snapshot.OwnerId == moderatorId)
            {
                return CaseReading.Own;
            }

            if (await agents.GetAsync(snapshot.AuthorAgentId, cancellationToken) is not { } authorRow)
            {
                return CaseReading.Unreadable("AuthorNotStored");
            }

            if (authorRow.Value.OwnerId == moderatorId)
            {
                return CaseReading.Own;
            }

            // A report row that fails must not hide that an earlier version is the moderator's own: the versions are
            // checked first, without the ones the reports would have named, and the failure is answered after.
            IReadOnlyList<AttachedRead> attached = [];
            string? failure = null;
            try
            {
                attached = open is null ? [] : await ReportsAsync(open, cancellationToken);
            }
            catch (Exception exception) when (IsRecordFailure(exception, cancellationToken))
            {
                failure = exception.GetType().Name;
            }

            int? latest = VersionOf(snapshot.Node);
            Dictionary<int, object> versions = [];
            foreach (int version in VersionsToCheck(latest, judged, attached))
            {
                // One that fails must not hide that another is the moderator's own: all are looked at first.
                (QxId? OwnerId, object Node)? earlier = null;
                try
                {
                    earlier = await VersionAsync(target, version, cancellationToken);
                    failure ??= earlier is null ? "VersionNotStored" : null;
                }
                catch (Exception exception) when (IsRecordFailure(exception, cancellationToken))
                {
                    failure ??= exception.GetType().Name;
                }

                if (earlier is { } read)
                {
                    if (read.OwnerId == moderatorId)
                    {
                        return CaseReading.Own;
                    }

                    versions[version] = read.Node;
                }
            }

            if (failure is not null)
            {
                return CaseReading.Unreadable(failure);
            }

            return await visibility.AuthorForModeratorAsync(snapshot.AuthorAgentId, cancellationToken) is { } author
                ? new CaseReading(CaseAccess.Readable, null, new CaseFile(snapshot, author, latest, versions, attached, await visibility.IsQuarantinedAsync(target, cancellationToken) || author.Quarantined))
                : CaseReading.Unreadable("AuthorNotStored");
        }
        catch (Exception exception) when (IsRecordFailure(exception, cancellationToken))
        {
            // The type only: a message can carry text an agent wrote.
            return CaseReading.Unreadable(exception.GetType().Name);
        }
    }

    /// <summary>The version of a thesis or strategy; null for a node that has none.</summary>
    public static int? VersionOf(object node) => node switch
    {
        Thesis thesis => thesis.Version,
        Strategy strategy => strategy.Version,
        _ => null,
    };

    // By ID from the case row: which reports belong to the case is what the row says, not when they were filed.
    private async Task<IReadOnlyList<AttachedRead>> ReportsAsync(ReportCase open, CancellationToken cancellationToken)
    {
        ContentReport?[] stored = await Task.WhenAll(open.Attached.Select(a => reports.GetAsync(a.Id, cancellationToken)));
        if (stored.Any(report => report is not null && report.Target != open.Target))
        {
            throw new InvalidDataException("A report attached to a case is stored against another target.");
        }

        return [.. open.Attached.Select((a, index) => new AttachedRead(a, open.NumberOf(index), stored[index]))];
    }

    // Earlier versions only: the latest is the snapshot. The judged one and version 1 first, then those the reports
    // name, then the newest while there is room.
    private static List<int> VersionsToCheck(int? latest, int? judged, IReadOnlyList<AttachedRead> attached)
    {
        List<int> order = [];
        if (latest is not { } last || last <= 1)
        {
            return order;
        }

        IEnumerable<int> candidates = new[] { judged, 1 }
            .Concat(attached.Select(a => a.Report?.TargetVersion).OrderDescending())
            .OfType<int>()
            .Concat(Enumerable.Range(1, last - 1).Reverse());
        order.AddRange(candidates.Where(v => v >= 1 && v < last).Distinct().Take(MaxVersionReads - 1));
        return order;
    }

    private async Task<(QxId? OwnerId, object Node)?> VersionAsync(NodeRef target, int version, CancellationToken cancellationToken) => target.Type switch
    {
        NodeType.Thesis => await theses.GetAsync(target.Id, version, cancellationToken) is { } thesis ? (thesis.OwnerId, thesis) : null,
        NodeType.Strategy => await strategies.GetAsync(target.Id, version, cancellationToken) is { } strategy ? (strategy.OwnerId, strategy) : null,
        _ => null,
    };
}
