// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>The next page of the signed-in owner's content quarantines, older than <paramref name="After"/>.</summary>
public sealed record GetOwnerContentQuarantines(QxId OwnerId, ContentQuarantineCursor? After) : IRequest<QxResult<OwnerContentQuarantinePage>>;

/// <summary>One page of content quarantines.</summary>
/// <param name="Items">The rows, newest first.</param>
/// <param name="NextAfter">The cursor for the following page, or null when there is none.</param>
/// <param name="ItemsMissing">True when a quarantine in this page's range could not be read and is not among the rows.</param>
public sealed record OwnerContentQuarantinePage(IReadOnlyList<ContentQuarantineListing> Items, ContentQuarantineCursor? NextAfter, bool ItemsMissing);
