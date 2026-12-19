// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// The merge rule every <see cref="IDirectionStore"/> applies, so the adapters agree. An entry reconciled from a stored
/// version is authoritative: its version part (owner, side, expiry, kill) replaces an older version's, a kill of the
/// same version is kept once recorded, and a pending side of that version or an earlier one is dropped. A provisional
/// entry (<see cref="DirectionEntry.Provisional"/>) never touches the version part: it only adds a pending side for a
/// later version than the one stored, beside every other side announced and not reconciled yet (a repeat renews its
/// lapse). The hidden decision comes from the later
/// generation either way.
/// </summary>
public static class DirectionMerge
{
    /// <summary>
    /// The entry to store and the write's outcome: <see cref="AggregateWrite.Stale"/> when the incoming hidden decision
    /// was refused (an older generation, or the same generation deciding the other way), whether or not the version
    /// part was applied; <see cref="AggregateWrite.Unchanged"/> when nothing changed. <paramref name="stored"/> is null
    /// when the thesis has no entry yet.
    /// </summary>
    /// <exception cref="ArgumentException">The two entries are of different theses or instruments.</exception>
    public static (DirectionEntry Merged, AggregateWrite Result) Merge(DirectionEntry? stored, DirectionEntry incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        if (stored is null)
        {
            return (incoming.Provisional
                ? incoming with { Version = 0, Side = MarketSide.None, Killed = false, Provisional = false, Pending = DirectionPendingSides.None.With(PendingOf(incoming)) }
                : incoming with { Pending = DirectionPendingSides.None }, AggregateWrite.Applied);
        }

        if (stored.ThesisId != incoming.ThesisId || stored.Instrument != incoming.Instrument)
        {
            throw new ArgumentException("Merge entries of one thesis on one instrument.", nameof(incoming));
        }

        DirectionEntry merged;
        if (incoming.Provisional)
        {
            // Every announced side of a version not reconciled yet is kept, competing announcements of one version
            // included; announcing one again renews its lapse.
            merged = incoming.Version > stored.Version
                ? stored with { Pending = stored.Pending.With(PendingOf(incoming)) }
                : stored;
        }
        else
        {
            merged = incoming.Version > stored.Version
                ? stored with { Version = incoming.Version, OwnerId = incoming.OwnerId, Side = incoming.Side, ExpiresAt = incoming.ExpiresAt, Killed = incoming.Killed }
                : incoming.Version == stored.Version ? stored with { Killed = stored.Killed || incoming.Killed } : stored;
            merged = merged with { Pending = merged.Pending.After(merged.Version) };
        }

        bool staleDecision = incoming.Generation < stored.Generation || (incoming.Generation == stored.Generation && incoming.Hidden != stored.Hidden);
        if (incoming.Generation > stored.Generation)
        {
            merged = merged with { Hidden = incoming.Hidden, Generation = incoming.Generation };
        }

        return (merged, staleDecision ? AggregateWrite.Stale : merged == stored ? AggregateWrite.Unchanged : AggregateWrite.Applied);
    }

    private static DirectionPending PendingOf(DirectionEntry provisional) =>
        new(provisional.Version, provisional.OwnerId, provisional.Side, provisional.ExpiresAt, provisional.LapsesAt < provisional.ExpiresAt ? provisional.LapsesAt : provisional.ExpiresAt);
}
