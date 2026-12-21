// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Moderators;

/// <summary>
/// Assigns or revokes the moderator role. The role goes only to an owner that exists and signs in with a
/// passkey: an owner without one could be taken over with a claim token, and the role must not travel with that.
/// An owner keeps at least one passkey once it has one, so the check holds afterwards. Both directions are safe
/// to repeat.
/// </summary>
public sealed class SetModeratorHandler(IOwnerStore owners, IOwnerCredentialStore credentials, IModeratorStore moderators, TimeProvider timeProvider)
    : IRequestHandler<SetModerator, QxResult<ModeratorChange>>
{
    public async Task<QxResult<ModeratorChange>> HandleAsync(SetModerator request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!AgentClaimRedemption.IsValidOperatorName(request.OperatorName))
        {
            return QxResult.Failure<ModeratorChange>(QxError.Invalid("operator", $"Name the operator with {AgentClaimRedemption.OperatorNameRule}."));
        }

        if (!request.Moderator)
        {
            return QxResult.Success(new ModeratorChange(request.OwnerId, false, await moderators.RevokeAsync(request.OwnerId, cancellationToken)));
        }

        if (await owners.GetAsync(request.OwnerId, cancellationToken) is null)
        {
            return QxResult.Failure<ModeratorChange>(QxError.NotFound("No owner has that ID."));
        }

        if (await credentials.CountPasskeysAsync(request.OwnerId, cancellationToken) == 0)
        {
            return QxResult.Failure<ModeratorChange>(QxError.Conflict("This owner has no passkey. A moderator must sign in with a passkey first; then assign the role."));
        }

        bool assigned = await moderators.AssignAsync(new ModeratorAssignment(request.OwnerId, request.OperatorName, timeProvider.GetUtcNow()), cancellationToken);
        return QxResult.Success(new ModeratorChange(request.OwnerId, true, assigned));
    }
}
