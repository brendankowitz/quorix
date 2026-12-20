// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>An existing Quorix strategy version (<c>st_…</c> and its version number) that imported theses declare.</summary>
public sealed record StrategyVersion(string Id, int Version);
