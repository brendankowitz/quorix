// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>Closes oldest first, with the watermark the source gave for them.</summary>
public sealed record PriceSeries(IReadOnlyList<PriceObservation> Closes, DateTimeOffset CompleteThrough);
