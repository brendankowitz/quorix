// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// An item read through a listing, with the time its listing entry was first written. A repair that
/// rewrites a listing keeps an existing entry's time and stamps only an entry it newly writes, so
/// <see cref="ListedAt"/> never moves once readers can see the entry. Ingestion-ordered reads (the digest)
/// order by it, so a listing repaired late is still read after every cursor already handed out.
/// </summary>
/// <param name="Item">The listed item.</param>
/// <param name="ListedAt">When the listing entry was first written, by the store's clock.</param>
public sealed record Listed<T>(T Item, DateTimeOffset ListedAt);
