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
    /// higher and be refused, which errs on the side of the limit. Not idempotent: each successful call is
    /// one unit, so callers consume once per accepted request. A <paramref name="ownerLimit"/> of null
    /// means the owner is not capped for this kind (reads and endorsements) and the owner counter is not touched.
    /// </remarks>
    Task<QuotaDecision> TryConsumeAsync(
        QxId agentId,
        QxId ownerId,
        QuotaKind kind,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        int agentLimit,
        int? ownerLimit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Units used from the <paramref name="subject"/>'s counter for <paramref name="kind"/> in the window that
    /// starts at <paramref name="windowStart"/>; zero when nothing was consumed. A read only: it consumes nothing
    /// and takes no lock, so a concurrent consume may already have moved the counter.
    /// </summary>
    Task<int> GetUsedAsync(QuotaSubject subject, QxId id, QuotaKind kind, DateTimeOffset windowStart, CancellationToken cancellationToken);
}
