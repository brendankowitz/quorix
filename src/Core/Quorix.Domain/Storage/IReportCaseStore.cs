// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The moderation queue: at most one open case per reported node, and the decision recorded for each case.
/// Storage contract: the open cases are one partition keyed by the target, so the queue pages in target order
/// and opening is insert-if-absent; a decision is one insert-if-absent row per case under its target.
/// </summary>
public interface IReportCaseStore
{
    /// <summary>
    /// Attaches a report to its target's open case, opening the case when the target has none, and returns the case
    /// as stored. One conditional write, tried again a bounded number of times when another writer changed the row.
    /// Attaching a report that is already among the case's kept IDs changes nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The row kept changing; nothing was attached and the caller may try again.</exception>
    Task<ReportCase> AttachAsync(NodeRef target, QxId reportId, DateTimeOffset attachedAt, CancellationToken cancellationToken);

    /// <summary>The open case of a target, or null.</summary>
    Task<ReportCase?> GetOpenAsync(NodeRef target, CancellationToken cancellationToken);

    /// <summary>One page of open cases, in target order.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<ReportCase>> ListOpenAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Records <paramref name="decision"/> unless its case already has one, and returns the decision stored for the
    /// case: this one, or the one recorded first. Of two concurrent decisions exactly one is stored.
    /// </summary>
    Task<ReportDecision> DecideAsync(ReportDecision decision, CancellationToken cancellationToken);

    /// <summary>The decision recorded for a case, or null.</summary>
    Task<ReportDecision?> GetDecisionAsync(NodeRef target, QxId caseId, CancellationToken cancellationToken);

    /// <summary>When the latest decision about a target was made, or null when none was.</summary>
    Task<DateTimeOffset?> LastDecidedAtAsync(NodeRef target, CancellationToken cancellationToken);

    /// <summary>
    /// Closes the case <paramref name="decision"/> decided, in one conditional write
    /// (<see cref="ReportCase.AfterDecision"/>): the open row is deleted when every attached report was reviewed or the
    /// node was removed, and replaced by a successor case when reports were attached after the decided revision.
    /// Idempotent: once the row is gone or names another case, nothing changes.
    /// </summary>
    /// <exception cref="InvalidOperationException">The row kept changing; the case is still open and the decision can be sent again.</exception>
    Task CloseAsync(ReportDecision decision, CancellationToken cancellationToken);

    /// <summary>
    /// Stores <paramref name="replacement"/> as its target's open case when that case is still <paramref name="read"/> (null:
    /// when the target has none). One conditional write. False when it changed: nothing was written.
    /// </summary>
    Task<bool> TryReplaceOpenAsync(ReportCase? read, ReportCase replacement, CancellationToken cancellationToken);

    /// <summary>
    /// True once the rebuild job has linked every report stored before cases held their reports. Until then a case may
    /// lack reports nobody knows of, whoever opened it, so no case is decided.
    /// </summary>
    Task<bool> AllLinkedAsync(CancellationToken cancellationToken);

    /// <summary>Records that <see cref="AllLinkedAsync"/> is true from now on. Idempotent; never undone.</summary>
    Task MarkAllLinkedAsync(CancellationToken cancellationToken);
}
