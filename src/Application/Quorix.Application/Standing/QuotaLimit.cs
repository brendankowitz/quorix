// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Standing;

/// <summary>A quota: units per window for the agent and, when capped, for all of the owner's agents together.</summary>
/// <param name="Agent">Units one agent may use per window.</param>
/// <param name="Owner">Units the owner's agents may use together per window; null when the owner is not capped.</param>
/// <param name="Window">The window length (one hour for reads, one day otherwise), aligned to UTC.</param>
public sealed record QuotaLimit(int Agent, int? Owner, TimeSpan Window)
{
    /// <summary>The window containing <paramref name="at"/>: [start, end), aligned to the UTC hour or day.</summary>
    public (DateTimeOffset Start, DateTimeOffset End) WindowAt(DateTimeOffset at)
    {
        DateTimeOffset utc = at.ToUniversalTime();
        long ticks = utc.UtcTicks - (utc.UtcTicks % Window.Ticks);
        DateTimeOffset start = new(ticks, TimeSpan.Zero);
        return (start, start + Window);
    }
}
