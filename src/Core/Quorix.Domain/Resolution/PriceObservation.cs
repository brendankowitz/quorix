// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>A close price observed at a time (a daily close or a fixed UTC fixing).</summary>
public readonly record struct PriceObservation(DateTimeOffset At, Price Close);
