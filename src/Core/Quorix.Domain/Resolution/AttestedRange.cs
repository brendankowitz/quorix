// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>Interval evidence for a <c>touch</c> claim: the extreme values seen from <paramref name="From"/> to <paramref name="To"/>.</summary>
public sealed record AttestedRange(MetricValue High, MetricValue Low, DateTimeOffset From, DateTimeOffset To);
