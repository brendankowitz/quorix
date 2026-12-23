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
    /// Opens <paramref name="reportCase"/> unless its target already has an open case:
    /// <see cref="WriteOutcome.Created"/>, or <see cref="WriteOutcome.AlreadyExists"/> (this case or another one).
    /// </summary>
    Task<WriteOutcome> TryOpenAsync(ReportCase reportCase, CancellationToken cancellationToken);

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

    /// <summary>Removes the open case of a target when it is the case with this ID. Idempotent.</summary>
    Task CloseAsync(NodeRef target, QxId caseId, CancellationToken cancellationToken);
}
