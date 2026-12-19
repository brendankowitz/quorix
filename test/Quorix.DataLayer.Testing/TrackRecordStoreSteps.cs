// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing;

/// <summary>Runs a resumable recount to its end, as the rebuild does across runs.</summary>
public static class TrackRecordStoreSteps
{
    /// <summary>
    /// Every step of <see cref="ITrackRecordStore.RecountInstrumentAsync"/> for <paramref name="pass"/>, at most
    /// <paramref name="agentsPerStep"/> agents a step; <see cref="AggregateWrite.Applied"/> when any step corrected anything.
    /// </summary>
    public static async Task<AggregateWrite> RecountInstrumentAsync(this ITrackRecordStore store, InstrumentRef instrument, string pass, CancellationToken cancellationToken, int agentsPerStep = 1)
    {
        ArgumentNullException.ThrowIfNull(store);
        bool applied = false;
        string? after = null;
        do
        {
            RecountStep step = await store.RecountInstrumentAsync(instrument, pass, after, agentsPerStep, cancellationToken);
            applied |= step.Result == AggregateWrite.Applied;
            after = step.Next;
        }
        while (after is not null);
        return applied ? AggregateWrite.Applied : AggregateWrite.Unchanged;
    }
}
