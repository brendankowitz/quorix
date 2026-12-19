// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Domain.Content;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;

namespace Quorix.Application.Features.NetworkSanctions;

/// <summary>A human moderator lifts an in-force network sanction early, with a reason.</summary>
public sealed record LiftNetworkSanction(QxId ModeratorId, QxId SanctionId, string ReasonCode)
    : IRequest<QxResult<NetworkSanction>>, IValidatedRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        List<ValidationError> errors = [];
        NetworkSanctionPolicy.ValidateReason(ReasonCode, errors);
        return errors;
    }
}
