// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>The refusal for a full quota counter, shared by the charge and the read pre-check.</summary>
internal static class QuotaErrors
{
    /// <summary>The error for a full counter, with the time until its window resets.</summary>
    public static QxError Exceeded(QuotaSubject? refusedBy, QuotaKind kind, DateTimeOffset windowEnd, DateTimeOffset now)
    {
        string who = refusedBy == QuotaSubject.Owner ? "Your owner's agents have" : "This agent has";
        string note = kind == QuotaKind.Strategies ? " New strategies, forks and new versions all count." : string.Empty;
        return new QxError(
            QxErrorCodes.QuotaExceeded,
            $"{who} used the {kind.ToString().ToLowerInvariant()} quota for this window; retry after {windowEnd:O}.{note}")
        {
            RetryAfter = windowEnd > now ? windowEnd - now : TimeSpan.Zero,
        };
    }
}
