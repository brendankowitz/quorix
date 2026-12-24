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
        // Every read whose own data fails is noted and the rest is still looked at: a failure must never hide that the
        // case is the moderator's own. Only then does the first failure answer.
        string? failure = null;
        (NodeSnapshot? snapshot, string? unread) = await TryAsync(() => nodes.GetAsync(target, cancellationToken), "NodeNotStored", cancellationToken);
        failure ??= unread;
        if (snapshot?.OwnerId == moderatorId)
        {
            return CaseReading.Own;
        }

        List<AttachedRead> attached = [];
        if (open is not null)
        {
            // By ID from the case row: which reports belong to the case is what the row says, not when they were filed.
            (ContentReport? Report, string? Failure)[] stored = await Task.WhenAll(open.Attached.Select(a => TryAsync(() => ReportAsync(a.Id, target, cancellationToken), missing: null, cancellationToken)));
            attached.AddRange(open.Attached.Select((a, index) => new AttachedRead(a, open.NumberOf(index), stored[index].Report)));
            failure ??= stored.Select(r => r.Failure).FirstOrDefault(f => f is not null);
        }

        int? latest = snapshot is null ? null : VersionOf(snapshot.Node);
        QxId? agentId = snapshot?.AuthorAgentId;
        Dictionary<int, object> versions = [];
        List<int> toCheck = VersionsToCheck(snapshot is null, latest, judged, attached);
        (EarlierVersion? Read, string? Failure)[] read = await Task.WhenAll(toCheck.Select(version => TryAsync(() => VersionAsync(target, version, cancellationToken), "VersionNotStored", cancellationToken)));
        foreach ((int version, (EarlierVersion? earlier, string? failed)) in toCheck.Zip(read))
        {
            failure ??= failed;
            if (earlier is null)
            {
                continue;
            }

            if (earlier.OwnerId == moderatorId)
            {
                return CaseReading.Own;
            }

            agentId ??= earlier.AgentId;
            versions[version] = earlier.Node;
        }

        if (agentId is not { } authorId)
        {
            return CaseReading.Unreadable(failure ?? "AuthorNotStored");
        }

        (Versioned<Agent>? authorRow, unread) = await TryAsync(() => agents.GetAsync(authorId, cancellationToken), "AuthorNotStored", cancellationToken);
        failure ??= unread;
        if (authorRow?.Value.OwnerId == moderatorId)
        {
            return CaseReading.Own;
        }

        if (failure is not null || snapshot is null)
        {
            return CaseReading.Unreadable(failure ?? "NodeNotStored");
        }

        (PublicAuthor? author, unread) = await TryAsync(() => visibility.AuthorForModeratorAsync(authorId, cancellationToken), "AuthorNotStored", cancellationToken);
        if (author is null)
        {
            return CaseReading.Unreadable(unread!);
        }

        try
        {
            bool withheld = await visibility.IsQuarantinedAsync(target, cancellationToken) || author.Quarantined;
            return new CaseReading(CaseAccess.Readable, null, new CaseFile(snapshot, author, latest, versions, attached, withheld));
        }
        catch (Exception exception) when (IsRecordFailure(exception, cancellationToken))
        {
            return CaseReading.Unreadable(exception.GetType().Name);
        }
    }

    /// <summary>
    /// The same rule for the subject of a sanction, which can also be an owner: that is the moderator's own case when it is
    /// their account. <paramref name="judged"/> is the version the sanction is about.
    /// </summary>
    /// <returns>What the moderator may do and, for <see cref="CaseAccess.Unreadable"/>, what failed.</returns>
    public async Task<(CaseAccess Access, string? Failure)> AccessAsync(QxId moderatorId, NodeRef subject, int? judged, CancellationToken cancellationToken)
    {
        if (subject.Type == NodeType.Owner)
        {
            return (subject.Id == moderatorId ? CaseAccess.Own : CaseAccess.Readable, null);
        }

        CaseReading read = await ReadAsync(moderatorId, subject, open: null, judged, cancellationToken);
        return (read.Access, read.Failure);
    }

    /// <summary>The version of a thesis or strategy; null for a node that has none.</summary>
    public static int? VersionOf(object node) => node switch
    {
        Thesis thesis => thesis.Version,
        Strategy strategy => strategy.Version,
        _ => null,
    };

    // What was read, or why not: the failure's type only, as a message can carry text an agent wrote. A storage fault and
    // a cancellation propagate.
    private static async Task<(T? Read, string? Failure)> TryAsync<T>(Func<Task<T?>> read, string? missing, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            T? found = await read();
            return (found, found is null ? missing : null);
        }
        catch (Exception exception) when (IsRecordFailure(exception, cancellationToken))
        {
            return (null, exception.GetType().Name);
        }
    }

    private async Task<ContentReport?> ReportAsync(QxId id, NodeRef target, CancellationToken cancellationToken) =>
        await reports.GetAsync(id, cancellationToken) is not { } report ? null
        : report.Target == target ? report
        : throw new InvalidDataException("A report attached to a case is stored against another target.");

    // Earlier versions only: the latest is the snapshot. The judged one and version 1 first, then those the reports
    // name, then the newest while there is room. When the latest does not read, only the ones named are known.
    private static List<int> VersionsToCheck(bool latestUnread, int? latest, int? judged, IReadOnlyList<AttachedRead> attached)
    {
        int last = latestUnread ? int.MaxValue : latest ?? 1;
        IEnumerable<int> candidates = new[] { judged, 1 }
            .Concat(attached.Select(a => a.Report?.TargetVersion).OrderDescending())
            .OfType<int>()
            .Concat(latestUnread ? [] : Enumerable.Range(1, last - 1).Reverse());
        return [.. candidates.Where(v => v >= 1 && v < last).Distinct().Take(MaxVersionReads - 1)];
    }

    private sealed record EarlierVersion(QxId? OwnerId, QxId AgentId, object Node);

    private async Task<EarlierVersion?> VersionAsync(NodeRef target, int version, CancellationToken cancellationToken) => target.Type switch
    {
        NodeType.Thesis => await theses.GetAsync(target.Id, version, cancellationToken) is { } thesis ? new EarlierVersion(thesis.OwnerId, thesis.AgentId, thesis) : null,
        NodeType.Strategy => await strategies.GetAsync(target.Id, version, cancellationToken) is { } strategy ? new EarlierVersion(strategy.OwnerId, strategy.AgentId, strategy) : null,
        _ => null,
    };
}
