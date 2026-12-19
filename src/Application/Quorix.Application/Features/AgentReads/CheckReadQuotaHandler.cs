// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Behaviors;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// Refuses with <see cref="QxErrorCodes.QuotaExceeded"/> when the agent's (or its capped owner's) read
/// counter is already full. Reads the counters only; it never consumes a unit.
/// </summary>
public sealed class CheckReadQuotaHandler(StandingReader standing, IQuotaStore quotas, TimeProvider timeProvider)
    : IRequestHandler<CheckReadQuota, QxResult<ReadCharged>>
{
    private static readonly ReadCharged Available = new();

    public async Task<QxResult<ReadCharged>> HandleAsync(CheckReadQuota request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        AgentStanding? agent = await standing.GetAsync(request.AgentId, cancellationToken);
        if (agent?.OwnerId is not { } ownerId || QuotaPolicy.For(agent.QuotaTier, QuotaKind.Reads) is not { } limit)
        {
            // The charge refuses these with the standing error; the pre-check leaves that to it.
            return QxResult.Success(Available);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        (DateTimeOffset start, DateTimeOffset end) = limit.WindowAt(now);
        if (await quotas.GetUsedAsync(QuotaSubject.Agent, request.AgentId, QuotaKind.Reads, start, cancellationToken) >= limit.Agent)
        {
            return QxResult.Failure<ReadCharged>(QuotaErrors.Exceeded(QuotaSubject.Agent, QuotaKind.Reads, end, now));
        }

        if (limit.Owner is { } ownerLimit && await quotas.GetUsedAsync(QuotaSubject.Owner, ownerId, QuotaKind.Reads, start, cancellationToken) >= ownerLimit)
        {
            return QxResult.Failure<ReadCharged>(QuotaErrors.Exceeded(QuotaSubject.Owner, QuotaKind.Reads, end, now));
        }

        return QxResult.Success(Available);
    }
}
