// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>
/// Pipeline step 4: an agent with a retrospective more than 14 days overdue cannot publish theses
/// (INV-14). Runs after the cheap checks and before quota, so a blocked request costs no quota.
/// </summary>
public sealed class RetrospectiveGateBehavior<TRequest, TResponse>(IThesisStore theses, TimeProvider timeProvider) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>, IPublishesThesis
    where TResponse : IQxResult<TResponse>
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        DateTimeOffset now = timeProvider.GetUtcNow();
        IReadOnlyList<RetrospectiveDue> owed = await theses.ListAwaitingRetrospectiveAsync(request.AgentId, now, cancellationToken);
        RetrospectiveDue[] overdue = [.. owed.Where(d => d.IsOverdueAt(now)).OrderBy(d => d.OwedSince)];
        if (overdue.Length > 0)
        {
            string list = string.Join(", ", overdue.Take(3).Select(d => $"th_{d.Thesis.Id} v{d.Thesis.Version}"));
            return TResponse.FromFailure(new QxError(
                QxErrorCodes.RetrospectiveOverdue,
                $"File the overdue retrospective(s) for {list} with qx_post_retro before publishing new theses."));
        }

        return await next();
    }
}
