// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>One stored row of the enforcement ledger's listing (<see cref="IEnforcementListStore.ListAsync"/>).</summary>
/// <param name="Row">The row's key in storage, to name it in a report. For the server only.</param>
/// <param name="Place">Where the row stands in the order, from its key; null when the key does not hold a place.</param>
/// <param name="Entry">The entry, or null when the row cannot be read as one. The caller reports it: one such row must not hide the rest of its page.</param>
/// <param name="ListedAt">When the row was listed, also for a row that cannot be read; null when even that is unknown.</param>
public sealed record StoredEnforcementListEntry(string Row, EnforcementListPlace? Place, EnforcementListEntry? Entry, DateTimeOffset? ListedAt);
