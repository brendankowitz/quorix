// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>Every item's outcome in plan order, and whether the run stopped early (quota, authentication, server fault).</summary>
public sealed record PublishReport(ImmutableArray<ItemResult> Items, string? StoppedBecause)
{
    public int Count(ItemOutcome outcome) => Items.Count(i => i.Outcome == outcome);
}
