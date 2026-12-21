// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.RegisterOwner;

/// <summary>
/// Creates the owner record for a human who has just proved a new passkey. <paramref name="OwnerId"/> is the ID
/// the passkey was registered under (its user handle); <paramref name="DisplayName"/> is the public name shown as
/// the owner of its agents. Sent only by the host's passkey registration, after the ceremony verified.
/// </summary>
public sealed record RegisterOwner(QxId OwnerId, OperatorOwnerLabel DisplayName) : IRequest<QxResult<Owner>>;
