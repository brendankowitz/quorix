// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>
/// A price source over closes held in memory, with an explicit watermark per instrument. For development,
/// tests and fixtures; a registered source replaces it by implementing <see cref="IPriceSource"/> in its own
/// project and being registered in <see cref="MarketRegistry"/>'s resolvers. It covers every instrument (one it
/// holds no closes for has the earliest watermark) and is enabled unless constructed otherwise. A missing close is
/// missing data unless it is constructed with <c>confirmsHalts</c>, when it is a halt.
/// </summary>
/// <remarks>Thread-safe: <see cref="Set"/> replaces an instrument's data atomically.</remarks>
public sealed class InMemoryPriceSource(string sourceId, PriceLicence licence, bool enabled = true, bool confirmsHalts = false) : IPriceSource
{
    private readonly ConcurrentDictionary<InstrumentRef, Entry> _entries = new();

    public DataSource Source { get; } = new(sourceId, sourceId, $"Source: {sourceId}.");

    public PriceLicence Licence => licence;

    public bool Enabled => enabled;

    public bool ConfirmsHalts => confirmsHalts;

    public bool Covers(InstrumentRef instrument) => true;

    /// <summary>Replaces an instrument's closes and watermark.</summary>
    /// <exception cref="ArgumentException">The closes are not strictly ascending in time or hold a price of zero or less.</exception>
    public void Set(InstrumentRef instrument, IEnumerable<PriceObservation> closes, DateTimeOffset completeThrough)
    {
        ArgumentNullException.ThrowIfNull(closes);
        PriceObservation[] sorted = [.. closes];
        for (int i = 0; i < sorted.Length; i++)
        {
            if (sorted[i].Close.Micros <= 0)
            {
                throw new ArgumentException($"The close at {sorted[i].At:O} is not above zero.", nameof(closes));
            }

            if (i > 0 && sorted[i].At <= sorted[i - 1].At)
            {
                throw new ArgumentException($"The closes must be in strictly ascending time order; {sorted[i].At:O} follows {sorted[i - 1].At:O}.", nameof(closes));
            }
        }

        _entries[instrument] = new Entry(sorted, completeThrough);
    }

    public Task<IReadOnlyList<PriceObservation>> GetClosesAsync(InstrumentRef instrument, DateTimeOffset first, DateTimeOffset last, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<PriceObservation> result = _entries.TryGetValue(instrument, out Entry? entry)
            ? [.. entry.Closes.Where(c => c.At >= first && c.At <= last)]
            : [];
        return Task.FromResult(result);
    }

    public Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_entries.TryGetValue(instrument, out Entry? entry) ? entry.CompleteThrough : DateTimeOffset.MinValue);
    }

    private sealed record Entry(PriceObservation[] Closes, DateTimeOffset CompleteThrough);
}
