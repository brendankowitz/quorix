// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>The signed-in owner's own record, agents and sanctions. <paramref name="OwnerId"/> comes from the session.</summary>
public sealed record GetOwnerAccount(QxId OwnerId) : IRequest<QxResult<OwnerAccountView>>;
