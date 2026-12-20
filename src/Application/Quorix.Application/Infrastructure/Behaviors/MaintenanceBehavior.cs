// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>
/// Pipeline step 0: while an operator has paused publishing (<see cref="IMaintenanceStore"/>), every agent write is
/// refused with <see cref="QxErrorCodes.PublishingPaused"/> (503) before anything else is read or charged. Reads go on.
/// One point read per write; the switch is read afresh every time, so a pause holds from the moment it is set.
/// </summary>
public sealed class MaintenanceBehavior<TRequest, TResponse>(IMaintenanceStore maintenance) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>, IAgentWrite
    where TResponse : IQxResult<TResponse>
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        return await maintenance.IsPublishingPausedAsync(cancellationToken)
            ? TResponse.FromFailure(QxError.PublishingPaused)
            : await next();
    }
}
