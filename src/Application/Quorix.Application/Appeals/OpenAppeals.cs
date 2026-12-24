// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Appeals;

/// <summary>
/// The list of appeals that wait for a moderator, kept as obligations of <see cref="Job"/>: one entry per appeal, under
/// the ID of the action that records it, so key order is oldest first.
/// </summary>
/// <remarks>
/// An entry is only a pointer. It is written before the appeal is recorded, so no recorded appeal lacks one, and removed
/// after the decision is. Whoever reads the list checks each entry against the subject's enforcement history
/// (<see cref="IsOpen"/>), so an entry that was left behind shows nothing. Every step can be repeated.
/// </remarks>
public sealed class OpenAppeals(IJobCheckpointStore jobs)
{
    /// <summary>The obligations' job name.</summary>
    public const string Job = "open-appeals";

    /// <summary>Lists the appeal that <paramref name="appealId"/> records or is about to record against <paramref name="subject"/>.</summary>
    public Task<VersionToken> AddAsync(NodeRef subject, QxId appealId, CancellationToken cancellationToken) =>
        jobs.RecordObligationAsync(Job, new JobObligation(appealId.ToString(), subject.ToString()), cancellationToken);

    /// <summary>Takes back the entry of a request that lost: another one recorded the appeal, or something else followed the sanction first. <paramref name="entry"/> is what <see cref="AddAsync"/> returned for it.</summary>
    public Task RemoveUnusedAsync(QxId appealId, VersionToken entry, CancellationToken cancellationToken) =>
        jobs.SettleObligationAsync(Job, appealId.ToString(), entry, cancellationToken);

    /// <summary>Takes a decided appeal off the list. The entry is written once more first, as only a known version can be removed.</summary>
    public async Task SettleAsync(NodeRef subject, QxId appealId, CancellationToken cancellationToken) =>
        await jobs.SettleObligationAsync(Job, appealId.ToString(), await AddAsync(subject, appealId, cancellationToken), cancellationToken);

    /// <summary>The appeal and subject an entry names.</summary>
    /// <exception cref="InvalidOperationException">The entry is malformed.</exception>
    public static (QxId AppealId, NodeRef Subject) Read(JobObligation entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return QxId.TryParse(entry.Key, out QxId appealId) && NodeRef.TryParse(entry.Value, out NodeRef subject)
            ? (appealId, subject)
            : throw new InvalidOperationException($"Obligation {entry.Key} of job {Job} is malformed; delete its row.");
    }

    /// <summary>
    /// True when <paramref name="action"/> records an appeal that nothing followed, neither a decision nor a withdrawal of
    /// the quarantine. A withdrawal copies the state it follows, so it is not an appeal itself.
    /// </summary>
    /// <exception cref="InvalidDataException">The sanction is not known: an earlier action of the chain is missing, or the appeal names none.</exception>
    public static bool IsOpen(IReadOnlyList<EnforcementAction> history, EnforcementAction action)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(action);
        if (action.Appeal != AppealState.Requested
            || history.Any(a => a.Supersedes == action.Id)
            || ContentQuarantineLinks.Original(history, action.Id) is not { } original)
        {
            return false;
        }

        return original.Supersedes is null && original.Id != action.Id
            ? !ContentQuarantineLinks.WasWithdrawn(original, action)
            : throw new InvalidDataException("The sanction this appeal is about is not in its subject's enforcement history.");
    }
}
