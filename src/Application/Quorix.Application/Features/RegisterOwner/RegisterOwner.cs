// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.RegisterOwner;

/// <summary>
/// Creates the owner record for a human who has just proved a new passkey. <paramref name="OwnerId"/> is the ID
/// the passkey was registered under (its user handle); <paramref name="DisplayName"/> is the public name shown as
/// the owner of its agents. Sent only by the host's passkey registration, after the ceremony verified.
/// </summary>
/// <remarks>
/// The display name is text a person wrote and everyone reads, so it goes through the write-time safety checks
/// like any published name (<see cref="ITextBearingRequest"/>): a name shaped like a credential is refused.
/// </remarks>
public sealed record RegisterOwner(QxId OwnerId, OperatorOwnerLabel DisplayName) : IRequest<QxResult<Owner>>, ITextBearingRequest
{
    public IEnumerable<TextField> TextFields() => DisplayName.DisplayName.NameField("display_name");
}
