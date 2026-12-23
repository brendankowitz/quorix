// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>One stored row of the enforcement ledger's listing (<see cref="IEnforcementListStore.ListAsync"/>).</summary>
/// <param name="Row">The row's key in storage, to name it in a report. For the server only.</param>
/// <param name="ListingId">The ID the row is ordered by, from its key; null when the key does not hold one.</param>
/// <param name="Entry">The entry, or null when the row cannot be read as one. The caller reports it: one such row must not hide the rest of its page.</param>
public sealed record StoredEnforcementListEntry(string Row, QxId? ListingId, EnforcementListEntry? Entry);
