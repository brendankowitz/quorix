// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>
/// A thesis version's server-stamped entry reference and the id of the price source that supplied it. The source is
/// null for an entry stored before it was recorded; such an entry matches no source.
/// </summary>
/// <param name="Observation">The entry close.</param>
/// <param name="Source">The supplying source's id (for example <c>ecb-fx</c>), or null when it was not recorded.</param>
public sealed record StampedEntry(PriceObservation Observation, string? Source);
