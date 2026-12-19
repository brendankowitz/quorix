// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Storage;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>
/// Pipeline step 5, innermost: consumes one unit of the request's quota from the agent and, where the
/// owner is capped, from the owner, both or neither (INV-13). Last, so requests refused by any other
/// check cost nothing. A full counter returns <see cref="QxErrorCodes.QuotaExceeded"/> with the time
/// until the window resets, which hosts send as 429 with Retry-After.
/// </summary>
public sealed class QuotaBehavior<TRequest, TResponse>(StandingReader standing, IQuotaStore quotas, TimeProvider timeProvider) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>, IQuotaCharged
    where TResponse : IQxResult<TResponse>
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        AgentStanding? agent = await standing.GetAsync(request.AgentId, cancellationToken);
        QuotaLimit? limit = agent is null ? null : QuotaPolicy.For(agent.QuotaTier, request.Quota);
        if (agent?.OwnerId is not { } ownerId || limit is null)
        {
            return TResponse.FromFailure(QxError.Forbidden("This agent may not make this request in its current standing; check qx_whoami."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        (DateTimeOffset start, DateTimeOffset end) = limit.WindowAt(now);
        QuotaDecision decision = await quotas.TryConsumeAsync(request.AgentId, ownerId, request.Quota, start, end, limit.Agent, limit.Owner, cancellationToken);
        if (!decision.Allowed)
        {
            string who = decision.RefusedBy == QuotaSubject.Owner ? "Your owner's agents have" : "This agent has";
            TimeSpan retryAfter = decision.WindowEnd > now ? decision.WindowEnd - now : TimeSpan.Zero;
            return TResponse.FromFailure(new QxError(
                QxErrorCodes.QuotaExceeded,
                $"{who} used the {request.Quota.ToString().ToLowerInvariant()} quota for this window; retry after {decision.WindowEnd:O}.")
            {
                RetryAfter = retryAfter,
            });
        }

        return await next();
    }
}
