// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>Quota counters per subject (agent or owner), kind and window.</summary>
public interface IQuotaStore
{
    /// <summary>
    /// Atomically consumes one unit for <paramref name="subjectId"/> in the window
    /// [<paramref name="windowStart"/>, <paramref name="windowEnd"/>) if fewer than <paramref name="limit"/>
    /// units are used; otherwise consumes nothing. Concurrent callers never push the count past the limit.
    /// Not idempotent: each call is one unit, so callers consume once per accepted request.
    /// </summary>
    Task<QuotaDecision> TryConsumeAsync(
        QxId subjectId,
        QuotaKind kind,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        int limit,
        CancellationToken cancellationToken);
}
