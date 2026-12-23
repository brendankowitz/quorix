// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// One process's hold on an ID generator instance number (see <see cref="QxId"/>): while the lease is
/// unexpired no other process may claim the slot, so no two processes mint IDs with the same instance.
/// </summary>
/// <param name="Pool">The group of processes that share one ID space; every slot of a pool is distinct.</param>
/// <param name="Slot">The instance number, 0 to <see cref="QxId.MaxGeneratorInstance"/>.</param>
/// <param name="Holder">A random value naming the holding process.</param>
/// <param name="ExpiresAt">When the hold lapses unless renewed.</param>
public sealed record InstanceSlotLease(string Pool, int Slot, string Holder, DateTimeOffset ExpiresAt)
{
    /// <summary>The slot; validated so a lease can never name an instance no generator may have.</summary>
    public int Slot { get; } = Slot is >= 0 and <= QxId.MaxGeneratorInstance ? Slot : throw new ArgumentOutOfRangeException(nameof(Slot));
}
