// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>A report attached to an open case, and when it was attached (before the report itself is stored).</summary>
public readonly record struct AttachedReport(QxId Id, DateTimeOffset AttachedAt);

/// <summary>
/// The open moderation case of one reported node. It knows its reports: how many were attached
/// (<see cref="Reports"/>, the case's revision) and the newest <see cref="MaxAttached"/> of their IDs. A report is
/// attached before it is stored, so a stored report always belongs to a case. Immutable: attaching and closing
/// build the next row, which the store writes on condition that the row has not changed.
/// </summary>
/// <param name="Id">The case: the ID of the first report attached to it, so no ID is minted for it.</param>
/// <param name="Target">The reported node (content or agent).</param>
/// <param name="OpenedAt">When that first report was attached.</param>
public sealed record ReportCase(QxId Id, NodeRef Target, DateTimeOffset OpenedAt)
{
    /// <summary>The most attached report IDs a case keeps: the newest ones.</summary>
    public const int MaxAttached = 20;

    /// <summary>How many reports were attached to this case. A moderator decides the case at the revision they read.</summary>
    public int Reports { get; init; }

    /// <summary>The newest attached reports, oldest first; the last one is report number <see cref="Reports"/>. Never default.</summary>
    public ImmutableArray<AttachedReport> Attached { get; init => field = value.IsDefault ? [] : value; } = [];

    /// <summary>
    /// False for a case an earlier build opened without linking its reports: reports stored before the first
    /// attachment are not in <see cref="Attached"/> until the rebuild job has linked them. Nobody decides it until then.
    /// </summary>
    public bool Linked { get; init; } = true;

    /// <summary>The case a first report opens.</summary>
    public static ReportCase Open(NodeRef target, QxId reportId, DateTimeOffset attachedAt) =>
        new(reportId, target, attachedAt) { Reports = 1, Attached = [new AttachedReport(reportId, attachedAt)] };

    /// <summary>The number of the attached report at <paramref name="index"/> of <see cref="Attached"/>, from 1.</summary>
    public int NumberOf(int index) => Reports - (Attached.Length - 1 - index);

    /// <summary>This case with one more report; this case itself when the report is already among the kept IDs.</summary>
    public ReportCase Attach(QxId reportId, DateTimeOffset attachedAt)
    {
        if (Attached.Any(a => a.Id == reportId))
        {
            return this;
        }

        ImmutableArray<AttachedReport> kept = Attached.Add(new AttachedReport(reportId, attachedAt));
        return this with { Reports = Reports + 1, Attached = kept.Length > MaxAttached ? kept.RemoveRange(0, kept.Length - MaxAttached) : kept };
    }

    /// <summary>
    /// This case linked to every report stored for its target: the reports are counted, numbered in the order they came
    /// and the newest kept. An attached report that is not stored (yet) stays attached. Only for a case that is not
    /// linked: the numbers change, which is safe because no moderator can have read one.
    /// </summary>
    public ReportCase Link(IEnumerable<AttachedReport> stored)
    {
        if (Linked)
        {
            throw new InvalidOperationException("The case is linked already; its reports keep their numbers.");
        }

        AttachedReport[] all = [.. Attached.Concat(stored).DistinctBy(a => a.Id).OrderBy(a => a.AttachedAt).ThenBy(a => a.Id.ToString(), StringComparer.Ordinal)];
        return this with { Reports = Math.Max(Reports, all.Length), Attached = [.. all.TakeLast(MaxAttached)], Linked = true };
    }

    /// <summary>
    /// What stays open once case <paramref name="caseId"/> is decided at <paramref name="revision"/>: this case
    /// unchanged when it is another case (a repeated close), nothing when every attached report was reviewed or the
    /// node was removed, and otherwise a successor that holds only the reports attached after the revision, under
    /// the first kept report's ID. A successor is linked: everything before it is decided.
    /// </summary>
    public ReportCase? AfterDecision(QxId caseId, int revision, bool removed)
    {
        if (Id != caseId)
        {
            return this;
        }

        if (removed || Reports <= revision)
        {
            return null;
        }

        // The report a case is named after belongs to that case whenever it was attached: an earlier build's case is
        // named after a report its row does not hold, and the successor must not take the decided case's ID.
        ImmutableArray<AttachedReport> later = [.. Attached.Where((a, index) => NumberOf(index) > revision && a.Id != caseId)];
        int reports = Reports - revision - (Attached.Where((a, index) => NumberOf(index) > revision).Count() - later.Length);
        return later.IsEmpty
            ? null
            : new ReportCase(later[0].Id, Target, later[0].AttachedAt) { Reports = reports, Attached = later };
    }

    public bool Equals(ReportCase? other) =>
        other is not null && Id == other.Id && Target == other.Target && OpenedAt == other.OpenedAt
        && Reports == other.Reports && Linked == other.Linked && Attached.SequenceEqual(other.Attached);

    public override int GetHashCode() => HashCode.Combine(Id, Target, OpenedAt, Reports, Linked);
}
