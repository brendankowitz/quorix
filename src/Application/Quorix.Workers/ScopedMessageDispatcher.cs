// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;

namespace Quorix.Workers;

/// <summary>
/// Sends a request through Medino inside its own Autofac lifetime scope. A <see cref="BackgroundService"/> is a
/// singleton, so it must not hold an <see cref="IMediator"/>: that would resolve scoped handlers from the root
/// container and keep them alive for the life of the host. Dispatch one unit of work (one queue message) per call.
/// </summary>
internal sealed class ScopedMessageDispatcher(ILifetimeScope root)
{
    public async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using ILifetimeScope scope = root.BeginLifetimeScope();
        IMediator mediator = scope.Resolve<IMediator>();
        return await mediator.SendAsync(request, cancellationToken);
    }
}
