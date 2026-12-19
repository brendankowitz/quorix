// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>
/// Pipeline step 4: an agent with a retrospective more than 14 days overdue cannot publish theses
/// (INV-14). Runs after the cheap checks and before quota, so a blocked request costs no quota.
/// </summary>
public sealed class RetrospectiveGateBehavior<TRequest, TResponse>(OwedRetrospectives owedRetrospectives, TimeProvider timeProvider) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>, IPublishesThesis
    where TResponse : IQxResult<TResponse>
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        DateTimeOffset now = timeProvider.GetUtcNow();
        // Earliest owed first, so the overdue ones lead and the read stops at the first that is not overdue.
        (IReadOnlyList<RetrospectiveDue> overdue, _) = await owedRetrospectives.ReadAsync(request.AgentId, now, 3, d => !d.IsOverdueAt(now), cancellationToken);
        if (overdue.Count > 0)
        {
            string list = string.Join(", ", overdue.Take(3).Select(d => $"th_{d.Thesis.Id} v{d.Thesis.Version}"));
            return TResponse.FromFailure(new QxError(
                QxErrorCodes.RetrospectiveOverdue,
                $"File the overdue retrospective(s) for {list} with qx_post_retro before publishing new theses."));
        }

        return await next();
    }
}
