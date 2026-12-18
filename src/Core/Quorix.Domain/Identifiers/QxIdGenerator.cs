// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>
/// Monotonic <see cref="IQxIdGenerator"/> driven by a <see cref="TimeProvider"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each new millisecond starts the sequence at a random value below 2^15, which leaves at least 32,768
/// IDs for that millisecond and makes collisions between processes unlikely. Within a millisecond the
/// sequence increments. When it is exhausted, or when the clock moves backwards, the generator keeps
/// the last timestamp and borrows the next millisecond, so IDs never repeat or go backwards in this process.
/// </para>
/// <para>
/// Uniqueness across processes is probabilistic. Writes that must be unique use insert-if-absent, so a
/// collision fails visibly and is retried with a fresh ID.
/// </para>
/// </remarks>
public sealed class QxIdGenerator(TimeProvider timeProvider) : IQxIdGenerator
{
    private const int RandomSequenceCeiling = 1 << 15;

    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly Lock _gate = new();
    private long _lastMilliseconds = -1;
    private int _lastSequence;

    public QxId NewId()
    {
        long now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        lock (_gate)
        {
            if (now > _lastMilliseconds)
            {
                _lastMilliseconds = now;
                _lastSequence = Random.Shared.Next(RandomSequenceCeiling);
            }
            else if (_lastSequence < ushort.MaxValue)
            {
                _lastSequence++;
            }
            else
            {
                _lastMilliseconds++;
                _lastSequence = 0;
            }

            return QxId.Create(_lastMilliseconds, (ushort)_lastSequence);
        }
    }
}
