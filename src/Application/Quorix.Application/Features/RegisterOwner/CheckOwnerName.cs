// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.RegisterOwner;

/// <summary>
/// Asks whether a person may register as an owner under <paramref name="DisplayName"/>, before their browser is
/// asked to create a passkey: the name passes the same write-time safety checks <see cref="RegisterOwner"/>
/// applies, and no owner is shown by it yet. Reserves nothing; <see cref="RegisterOwner"/> decides again.
/// </summary>
public sealed record CheckOwnerName(OperatorOwnerLabel DisplayName) : IRequest<QxResult<OperatorOwnerLabel>>, ITextBearingRequest
{
    public IEnumerable<TextField> TextFields() => DisplayName.DisplayName.NameField("display_name");
}
