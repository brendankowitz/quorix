// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>One page of <see cref="IMaintenanceStore.ClearAggregatesAsync"/>.</summary>
/// <param name="Deleted">The rows the page held, all deleted.</param>
/// <param name="ContinuationToken">Where the next page starts; null once the scan has reached the end.</param>
public sealed record AggregateClearing(int Deleted, string? ContinuationToken);
