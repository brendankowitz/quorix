// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Writes;

/// <summary>
/// The write path (INV-12): enqueue the accepted message with a 30-second invisibility delay, write the
/// node to its home partition in one atomic batch, run the projections, append the hash to the
/// transparency log. Every step is idempotent because the ID and hash were fixed before the first call.
/// </summary>
/// <remarks>
/// If the process dies after the enqueue, the message reappears and a worker replays it
/// (<c>ReplayAcceptedWrite</c>): it finishes the projections when the home write landed, and discards
/// the message when it did not and can no longer land. A home write is never started later than
/// <see cref="HomeWriteDeadline"/> after acceptance, which is what lets the replay tell an abandoned
/// write from one still in flight. <see cref="IWorkQueue{T}.EnqueueAsync"/> returns no receipt, so the
/// API cannot delete its own message after success; the worker's replay is then a no-op.
/// </remarks>
public sealed class WriteCommitter(
    IAcceptedQueue queue,
    ITransparencyLog log,
    WriteSafetyContext safety,
    EnforcementService enforcement,
    IQxIdGenerator ids,
    RulesOptions rules,
    IWriteJournal journal,
    IContentQuarantineStore quarantines,
    TimeProvider timeProvider)
{
    /// <summary>How long the accepted message stays invisible, giving the API time to finish first.</summary>
    public static readonly TimeSpan AcceptedInvisibility = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The latest time after acceptance at which the home write may start. Past it the request fails and the
    /// replay, once its abandonment window has passed, discards the message; see
    /// <c>ReplayAcceptedWriteHandler.AbandonAfter</c>, which must exceed this plus one storage call.
    /// </summary>
    public static readonly TimeSpan HomeWriteDeadline = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Commits <paramref name="write"/>. A different object already stored under the same key is a conflict,
    /// never overwritten. A quarantine requested for this request is fixed in the accepted message and
    /// applied before the home write, so the node is never visible unquarantined and replay re-applies it.
    /// If the home write then loses to a different object, the quarantine is withdrawn.
    /// </summary>
    public async Task<QxResult<WriteReceipt>> CommitAsync(PendingWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        AcceptedQuarantine? quarantine = safety.TakeQuarantine() is { } reason
            ? new AcceptedQuarantine(ids.NewId(), reason, rules.CurrentVersion)
            {
                AgentId = write.AuthorAgentId,
                SubjectVersion = write.Node.Type is NodeType.Thesis or NodeType.Strategy ? write.Version : null,
                SubjectHash = write.Hash,
            }
            : null;
        AcceptedWrite accepted = new(write.Node, write.Version, write.Hash, write.AcceptedAt) { Quarantine = quarantine, Attestation = write.Attestation };

        // Noted first, so a retry under the same idempotency key resumes this write whatever fails later.
        await journal.NoteAsync(new IdempotentWrite(accepted) { Children = write.Children }, cancellationToken);
        await queue.EnqueueAsync(accepted, AcceptedInvisibility, cancellationToken);
        if (quarantine is not null)
        {
            QxResult<EnforcementAction> applied = await ApplyQuarantineAsync(enforcement, quarantines, write.Node, quarantine, write.AcceptedAt, cancellationToken);
            if (!applied.IsSuccess)
            {
                return QxResult.Failure<WriteReceipt>(applied.Error!);
            }
        }

        if (timeProvider.GetUtcNow() - write.AcceptedAt > HomeWriteDeadline)
        {
            throw new TimeoutException($"The write of {write.Node} did not reach its home partition within {HomeWriteDeadline} of acceptance and was abandoned; send the request again.");
        }

        WriteOutcome outcome = await write.WriteHome(cancellationToken);
        if (outcome == WriteOutcome.Conflict)
        {
            // The quarantine was applied to the node before the write; the node holds someone else's
            // content now (a lost revision race), so this request's quarantine must not hide it.
            if (quarantine is not null)
            {
                await enforcement.WithdrawAsync(write.Node, quarantine.ActionId, cancellationToken);
            }

            return QxResult.Failure<WriteReceipt>(QxError.Conflict("A different object is already stored under this ID; send the request again to get a new ID."));
        }

        await write.Project(cancellationToken);
        await log.AppendAsync(write.Node, write.Version, write.Hash, write.AcceptedAt, cancellationToken);
        return QxResult.Success(new WriteReceipt(write.Node, write.Version, write.Hash, write.AcceptedAt, outcome == WriteOutcome.AlreadyExists) { Children = write.Children });
    }

    /// <summary>
    /// Applies an accepted quarantine under its fixed action ID and rules version, decided at the write's
    /// <paramref name="acceptedAt"/>; all come from the accepted message, so a replay rebuilds the identical
    /// action (even after the rules version changed) and applying it twice records it once.
    /// </summary>
    public static async Task<QxResult<EnforcementAction>> ApplyQuarantineAsync(
        EnforcementService enforcement,
        IContentQuarantineStore quarantines,
        NodeRef node,
        AcceptedQuarantine quarantine,
        DateTimeOffset acceptedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(enforcement);
        ArgumentNullException.ThrowIfNull(quarantines);
        ArgumentNullException.ThrowIfNull(quarantine);
        QxResult<EnforcementAction> applied = await enforcement.ApplyAsync(
            new SanctionDecision(node, SanctionStep.ContentQuarantine, quarantine.ReasonCode, [node], DecisionMaker.Automated, [], SanctionPolicy.MaxQuarantine),
            new FixedSanction(quarantine.ActionId, acceptedAt, quarantine.RulesVersion) { SubjectVersion = quarantine.SubjectVersion, SubjectHash = quarantine.SubjectHash, AuthorId = quarantine.AgentId },
            cancellationToken);
        if (applied.IsSuccess && quarantine.AgentId is { } agentId)
        {
            WriteOutcome listed = await quarantines.TryAddAsync(new ContentQuarantinePointer(agentId, quarantine.ActionId, node, acceptedAt), cancellationToken);
            if (listed == WriteOutcome.Conflict)
            {
                throw new InvalidOperationException($"The quarantine pointer for {quarantine.ActionId} already names a different action.");
            }
        }

        return applied;
    }
}
