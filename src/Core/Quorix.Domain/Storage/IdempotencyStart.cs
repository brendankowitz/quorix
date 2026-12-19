// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The outcome of <see cref="IIdempotencyStore.TryStartAsync"/>.</summary>
/// <param name="Started">True when this caller now owns the key and must run the request.</param>
/// <param name="Record">The stored record: the caller's own when started, otherwise the one already there.</param>
public sealed record IdempotencyStart(bool Started, Versioned<IdempotencyRecord> Record);
