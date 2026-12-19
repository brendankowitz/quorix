// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.AgentReads;

/// <summary>The quota behavior does the work; reaching the handler means the unit was consumed.</summary>
public sealed class ChargeReadHandler : IRequestHandler<ChargeRead, QxResult<ReadCharged>>
{
    private static readonly ReadCharged Charged = new();

    public Task<QxResult<ReadCharged>> HandleAsync(ChargeRead request, CancellationToken cancellationToken) =>
        Task.FromResult(QxResult.Success(Charged));
}
