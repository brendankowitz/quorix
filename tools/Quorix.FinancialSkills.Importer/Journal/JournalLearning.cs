// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>A row of the current-learnings table at the top of <c>learnings.md</c>.</summary>
/// <param name="Line">1-based line number, for warnings.</param>
/// <param name="Id">The learning's id in the table.</param>
/// <param name="Statement">The candidate rule change, in words.</param>
/// <param name="Status">The local status as written (<c>hypothesis</c>, <c>adopted</c>, <c>retired</c>).</param>
/// <param name="RetroIds">The evidence column's retro ids, as retro file stems.</param>
public sealed record JournalLearning(int Line, string Id, string Statement, string Status, ImmutableArray<string> RetroIds);
