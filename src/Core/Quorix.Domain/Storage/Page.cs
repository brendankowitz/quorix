// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// One page of a list. <see cref="ContinuationToken"/> is opaque: pass it back unchanged to read the
/// next page; null means there are no more items. A page may hold fewer than the requested limit
/// (even none) while a token is still returned.
/// </summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? ContinuationToken);
