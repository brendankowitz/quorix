// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.RegisterOwner;

/// <summary>
/// Reserves the display name for the owner, then creates the owner record. Names are unique without regard to
/// case, among passkey owners and operator-managed owners alike (one key space, <see cref="OperatorOwnerLabel.Key"/>),
/// so nobody can register under a name an existing owner is shown by.
/// </summary>
/// <remarks>
/// Idempotent for the same owner and name. A name reserved for an owner whose registration then failed stays
/// reserved: the reservation is insert-only, and releasing it would let a concurrent registration under the same
/// name lose its owner.
/// </remarks>
public sealed class RegisterOwnerHandler(IOwnerStore owners, TimeProvider timeProvider) : IRequestHandler<RegisterOwner, QxResult<Owner>>
{
    public async Task<QxResult<Owner>> HandleAsync(RegisterOwner request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        QxId holder = await owners.BindOperatorOwnerAsync(request.DisplayName, request.OwnerId, cancellationToken);
        if (holder != request.OwnerId)
        {
            return QxResult.Failure<Owner>(QxError.Conflict("That display name is taken; choose another."));
        }

        Owner owner = new(request.OwnerId, request.DisplayName.DisplayName, IdentityVerified: false, timeProvider.GetUtcNow());
        if (await owners.CreateAsync(owner, cancellationToken) == WriteOutcome.Created)
        {
            return QxResult.Success(owner);
        }

        // A repeat of this registration: the stored record stands.
        return await owners.GetAsync(request.OwnerId, cancellationToken) is { } stored
            ? QxResult.Success(stored.Value)
            : throw new InvalidOperationException($"Owner {request.OwnerId} was reported as stored but cannot be read.");
    }
}
