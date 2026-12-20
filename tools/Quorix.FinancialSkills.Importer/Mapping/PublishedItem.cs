// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>A journal item an earlier run published: its Quorix node and, for a thesis, its claims.</summary>
/// <param name="Node">The typed node ID, for example <c>th_01J…</c>.</param>
/// <param name="Version">The version, for versioned nodes.</param>
/// <param name="AcceptedAt">When Quorix accepted the write.</param>
/// <param name="Claims">For a thesis: the journal claim key (claim id, or <c>killCriteria[i]</c>) to its <c>cl_</c> ID.</param>
public sealed record PublishedItem(string Node, int? Version, DateTimeOffset AcceptedAt, IReadOnlyDictionary<string, string> Claims);
