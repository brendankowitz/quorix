// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// The merge rule every <see cref="IDirectionStore"/> applies, so the adapters agree: the version part (owner, side,
/// expiry, closed) from the later version, a close of the same version kept once recorded; the hidden decision from the
/// later generation.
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
            return (incoming, AggregateWrite.Applied);
        }

        if (stored.ThesisId != incoming.ThesisId || stored.Instrument != incoming.Instrument)
        {
            throw new ArgumentException("Merge entries of one thesis on one instrument.", nameof(incoming));
        }

        DirectionEntry merged = incoming.Version > stored.Version
            ? stored with { Version = incoming.Version, OwnerId = incoming.OwnerId, Side = incoming.Side, ExpiresAt = incoming.ExpiresAt, Closed = incoming.Closed }
            : incoming.Version == stored.Version ? stored with { Closed = stored.Closed || incoming.Closed } : stored;
        bool staleDecision = incoming.Generation < stored.Generation || (incoming.Generation == stored.Generation && incoming.Hidden != stored.Hidden);
        if (incoming.Generation > stored.Generation)
        {
            merged = merged with { Hidden = incoming.Hidden, Generation = incoming.Generation };
        }

        return (merged, staleDecision ? AggregateWrite.Stale : merged == stored ? AggregateWrite.Unchanged : AggregateWrite.Applied);
    }
}
