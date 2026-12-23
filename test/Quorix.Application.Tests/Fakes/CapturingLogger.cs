// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;

namespace Quorix.Application.Tests.Fakes;

internal sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly Lock _gate = new();
    private readonly List<(LogLevel Level, EventId EventId, string Message)> _entries = [];
    private readonly List<Exception> _exceptions = [];

    public IReadOnlyList<(LogLevel Level, EventId EventId, string Message)> Entries { get { lock (_gate) { return [.. _entries]; } } }

    /// <summary>The exceptions passed to the log, which a sink would write out with their messages.</summary>
    public IReadOnlyList<Exception> Exceptions { get { lock (_gate) { return [.. _exceptions]; } } }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _entries.Add((logLevel, eventId, formatter(state, exception)));
            if (exception is not null)
            {
                _exceptions.Add(exception);
            }
        }
    }
}
