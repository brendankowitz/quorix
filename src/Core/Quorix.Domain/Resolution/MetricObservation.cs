// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>A value of a claim's metric observed at a time (for example a fiscal-year fundamental or an excess return).</summary>
public readonly record struct MetricObservation(DateTimeOffset At, MetricValue Value);
