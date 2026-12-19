// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Domain.Content;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;

namespace Quorix.Application.Features.NetworkSanctions;

/// <summary>
/// A human moderator blocks or throttles a network for a while. <paramref name="ModeratorId"/> comes from
/// the moderator's session. Hosts enforce in-force sanctions before authentication.
/// </summary>
public sealed record ApplyNetworkSanction(QxId ModeratorId, NetworkPrefix Network, NetworkSanctionAction Action, string ReasonCode, TimeSpan Duration)
    : IRequest<QxResult<NetworkSanction>>, IValidatedRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        List<ValidationError> errors = [];
        NetworkSanctionPolicy.ValidateNetwork(Network, errors);
        NetworkSanctionPolicy.ValidateReason(ReasonCode, errors);
        if (Action is not (NetworkSanctionAction.Block or NetworkSanctionAction.Throttle))
        {
            errors.Add(new ValidationError("action", "Set action to block or throttle; lift a sanction with its own request."));
        }

        if (Duration < NetworkSanctionPolicy.MinDuration || Duration > NetworkSanctionPolicy.MaxDuration)
        {
            errors.Add(new ValidationError("duration", $"Choose a duration from {NetworkSanctionPolicy.MinDuration.TotalMinutes:0} minute to {NetworkSanctionPolicy.MaxDuration.TotalDays:0} days."));
        }

        return errors;
    }
}
