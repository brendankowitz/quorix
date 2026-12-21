// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.RegisterOwner;

/// <summary>Refuses a name an owner already holds (passkey owners and operator-managed owners share one key space).</summary>
public sealed class CheckOwnerNameHandler(IOwnerStore owners) : IRequestHandler<CheckOwnerName, QxResult<OperatorOwnerLabel>>
{
    public async Task<QxResult<OperatorOwnerLabel>> HandleAsync(CheckOwnerName request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await owners.FindOperatorOwnerAsync(request.DisplayName, cancellationToken) is null
            ? QxResult.Success(request.DisplayName)
            : QxResult.Failure<OperatorOwnerLabel>(QxError.Conflict("That display name is taken; choose another."));
    }
}
