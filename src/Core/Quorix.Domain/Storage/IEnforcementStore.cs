// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Sanctions and appeals, append-only.</summary>
public interface IEnforcementStore
{
    /// <summary>Appends an action. Idempotent by action ID; never updates or deletes.</summary>
    Task<WriteOutcome> AppendAsync(EnforcementAction action, CancellationToken cancellationToken);

    /// <summary>
    /// Appends an action that supersedes another, allowing at most one successor per superseded action.
    /// The successor is first reserved under the superseded action's ID, insert-if-absent, so of two
    /// concurrent successors exactly one wins. Returns the winner: <paramref name="successor"/>, or the
    /// successor reserved earlier. The winner is appended before returning, so a reservation left behind
    /// by a crash is completed by the next call; the append's outcome is returned with it, and is
    /// <see cref="WriteOutcome.Conflict"/> when a different action is already stored under the winner's ID.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="successor"/> supersedes nothing.</exception>
    Task<SuccessorAppend> AppendSuccessorAsync(EnforcementAction successor, CancellationToken cancellationToken);

    /// <summary>Actions against a subject, newest first.</summary>
    Task<Page<EnforcementAction>> ListAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary><see cref="ListAsync"/> with the time each action was first recorded.</summary>
    Task<Page<RecordedEnforcementAction>> ListRecordedAsync(NodeRef subject, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// One action of a subject's history as <see cref="ListRecordedAsync"/> returns it, without reading the rest; null when
    /// the history does not hold it.
    /// </summary>
    Task<RecordedEnforcementAction?> GetRecordedAsync(NodeRef subject, QxId actionId, CancellationToken cancellationToken);

    /// <summary>
    /// The successor that <see cref="AppendSuccessorAsync"/> reserved for an action, or null. A crash can leave one that its
    /// subject's history does not hold yet: only <see cref="GetRecordedAsync"/> says that it was recorded, and when.
    /// </summary>
    Task<EnforcementAction?> GetSuccessorAsync(QxId actionId, CancellationToken cancellationToken);

    /// <summary>
    /// One page of every stored action, in no set order, for the quarantine-pointer rebuild. A page may be
    /// empty while a token is still returned. A row that cannot be read comes back without its action. Not used
    /// by a public read.
    /// </summary>
    Task<Page<StoredEnforcementAction>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken);
}
