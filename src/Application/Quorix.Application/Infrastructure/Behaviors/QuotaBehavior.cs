// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Standing;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>
/// Pipeline step 5, innermost: consumes one unit of the request's quota from the agent and, where the
/// owner is capped, from the owner, both or neither (INV-13). Last, so requests refused by any other
/// check cost nothing. A full counter returns <see cref="QxErrorCodes.QuotaExceeded"/> with the time
/// until the window resets, which hosts send as 429 with Retry-After.
/// </summary>
public sealed class QuotaBehavior<TRequest, TResponse>(QuotaCharger charger) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>, IQuotaCharged
    where TResponse : IQxResult<TResponse>
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        return await charger.ChargeAsync(request.AgentId, request.Quota, cancellationToken) is { } refusal
            ? TResponse.FromFailure(refusal)
            : await next();
    }
}
