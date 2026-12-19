// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;

namespace Quorix.Workers.Tests;

/// <summary>Every log entry the workers wrote, with its level, event ID and rendered message.</summary>
internal sealed class LogSink
{
    private readonly Lock _gate = new();
    private readonly List<(LogLevel Level, int EventId, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, int EventId, string Message)> Entries { get { lock (_gate) { return [.. _entries]; } } }

    public void Add(LogLevel level, int eventId, string message)
    {
        lock (_gate)
        {
            _entries.Add((level, eventId, message));
        }
    }
}
