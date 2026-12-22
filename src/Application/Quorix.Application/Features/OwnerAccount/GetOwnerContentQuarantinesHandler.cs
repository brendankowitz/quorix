// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>Reads the next page of the owner's content quarantines.</summary>
public sealed class GetOwnerContentQuarantinesHandler(
    IOwnerStore owners,
    IAgentStore agents,
    OwnerContentQuarantines content) : IRequestHandler<GetOwnerContentQuarantines, QxResult<OwnerContentQuarantinePage>>
{
    public async Task<QxResult<OwnerContentQuarantinePage>> HandleAsync(GetOwnerContentQuarantines request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await owners.GetAsync(request.OwnerId, cancellationToken) is null)
        {
            return QxResult.Failure<OwnerContentQuarantinePage>(QxError.NotFound("This owner no longer exists."));
        }

        IReadOnlyList<Agent> mine = await OwnerAgents.ReadAllAsync(owners, agents, request.OwnerId, cancellationToken);
        (List<ContentQuarantineListing> rows, QxId? next) = await content.ReadAsync(mine, request.After, cancellationToken);
        return QxResult.Success(new OwnerContentQuarantinePage(rows, next));
    }
}
