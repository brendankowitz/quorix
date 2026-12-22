// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>The next page of the signed-in owner's content quarantines, older than <paramref name="After"/>.</summary>
public sealed record GetOwnerContentQuarantines(QxId OwnerId, QxId? After) : IRequest<QxResult<OwnerContentQuarantinePage>>;

/// <summary>One page of content quarantines. <paramref name="NextAfter"/> is the cursor for the following page.</summary>
public sealed record OwnerContentQuarantinePage(IReadOnlyList<ContentQuarantineListing> Items, QxId? NextAfter);
