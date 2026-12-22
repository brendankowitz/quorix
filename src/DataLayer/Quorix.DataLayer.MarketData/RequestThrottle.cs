// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// Spaces requests at least <c>1 / maxPerSecond</c> apart, across every caller of this instance. The resolution job is
/// the only process that calls the sources, and it runs one replica at a time, so an in-process limit holds the
/// source's limit for the platform.
/// </summary>
internal sealed class RequestThrottle(int maxPerSecond, TimeProvider timeProvider)
{
    private readonly TimeSpan _interval = maxPerSecond > 0
        ? TimeSpan.FromTicks(TimeSpan.TicksPerSecond / maxPerSecond)
        : throw new ArgumentOutOfRangeException(nameof(maxPerSecond), maxPerSecond, "Allow at least one request a second.");

    private readonly Lock _lock = new();
    private DateTimeOffset _next = DateTimeOffset.MinValue;

    /// <summary>Takes the next free slot and waits until it comes.</summary>
    public Task WaitAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset slot;
        lock (_lock)
        {
            slot = _next > now ? _next : now;
            _next = slot + _interval;
        }

        return slot > now ? Task.Delay(slot - now, timeProvider, cancellationToken) : Task.CompletedTask;
    }
}
