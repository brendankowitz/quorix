// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>Quota counters per agent and per owner, kind and window.</summary>
public interface IQuotaStore
{
    /// <summary>
    /// Consumes one unit from the agent's counter and, when <paramref name="ownerLimit"/> is given, from
    /// the owner's counter, for the window [<paramref name="windowStart"/>, <paramref name="windowEnd"/>).
    /// Both or neither: if either counter is at its limit, no unit is consumed from either, and
    /// <see cref="QuotaDecision.RefusedBy"/> names the full one. Concurrent callers never push a counter
    /// past its limit.
    /// </summary>
    /// <remarks>
    /// Agent and owner counters live in different partitions, so implementations may consume the agent
    /// unit first (ETag-conditional) and give it back when the owner counter refuses. The compensation
    /// completes before the call returns; a concurrent caller can briefly see the agent counter one
    /// higher and be refused, which errs on the side of the limit. A <paramref name="ownerLimit"/> of null
    /// means the owner is not capped for this kind (reads and endorsements) and the owner counter is not touched.
    /// <para>
    /// Without a <paramref name="chargeId"/> each successful call is one unit, so callers consume once per
    /// accepted request. With one, the call is safe to repeat: every call by this agent with the same kind and
    /// ID together takes one unit from each counter, whatever window the later calls name and however full the
    /// counters are by then, and it is allowed once that unit is taken. Each counter moves in one atomic step
    /// with the note that this ID took its unit, so a call that failed half way holds what it took and the
    /// next call takes only the rest. A refused call holds nothing, so the ID can be charged later; only where calls with
    /// one ID overlap can the owner's unit stay with the ID after a refusal, and the next call then uses it.
    /// The counts returned are always those of the window asked for.
    /// </para>
    /// </remarks>
    Task<QuotaDecision> TryConsumeAsync(
        QxId agentId,
        QxId ownerId,
        QuotaKind kind,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        int agentLimit,
        int? ownerLimit,
        Guid? chargeId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Units used from the <paramref name="subject"/>'s counter for <paramref name="kind"/> in the window that
    /// starts at <paramref name="windowStart"/>; zero when nothing was consumed. A read only: it consumes nothing
    /// and takes no lock, so a concurrent consume may already have moved the counter.
    /// </summary>
    Task<int> GetUsedAsync(QuotaSubject subject, QxId id, QuotaKind kind, DateTimeOffset windowStart, CancellationToken cancellationToken);

    /// <summary>
    /// Forgets charge IDs of the agent, and of <paramref name="ownerId"/> when given, whose window ended at or before
    /// <paramref name="endedBefore"/>, at most <see cref="PurgeBatch"/> for each. The units stay counted; only a
    /// repeat of a forgotten ID would be charged again, so forget none that a request may still retry.
    /// </summary>
    Task PurgeChargesAsync(QxId agentId, QxId? ownerId, DateTimeOffset endedBefore, CancellationToken cancellationToken);

    /// <summary>The most charge IDs one purge forgets per subject, so a purge stays a bounded side task of a request.</summary>
    public const int PurgeBatch = 100;
}
