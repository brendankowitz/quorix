// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// The structured form of one prose learning: a Quorix learning is a strategy parameter, a signed decimal delta
/// and a direction in a context, never prose, so the person importing states it.
/// </summary>
/// <param name="Parameter">The strategy parameter the learning adjusts.</param>
/// <param name="Delta">A decimal string with at most six decimal places, for example <c>0.01</c>; the config loader checks it.</param>
/// <param name="Direction">Whether the change tightens or loosens the strategy.</param>
/// <param name="Context">Context dimension names to tags; empty for any context.</param>
public sealed record LearningMapping(StrategyParameter Parameter, string Delta, LearningDirection Direction, IReadOnlyDictionary<string, IReadOnlyList<string>> Context);
