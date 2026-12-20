// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.FinancialSkills.Importer.Journal;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>Every planned write in send order (strategies, theses, retrospectives, learnings), and journal-wide warnings.</summary>
public sealed record ImportPlan(ImmutableArray<PlannedWrite> Items, ImmutableArray<ImportWarning> Warnings)
{
    public int Count(PlanStatus status) => Items.Count(i => i.Status == status);
}
