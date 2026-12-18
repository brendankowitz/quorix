// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>
/// Monotonic <see cref="IQxIdGenerator"/> driven by a <see cref="TimeProvider"/>.
/// </summary>
/// <remarks>
/// <para>
/// Every ID carries this generator's <see cref="QxIdGeneratorOptions.InstanceId"/>, so generators
/// configured with different instance numbers never collide, whatever their clocks say.
/// </para>
/// <para>
/// Each new millisecond starts the 12-bit sequence at a random value below 2,048, which leaves at
/// least 2,048 IDs for that millisecond and keeps the sequence from revealing a per-millisecond count.
/// Within a millisecond the sequence increments. When it is exhausted, or when the clock moves
/// backwards, the generator keeps the last timestamp and borrows the next millisecond, so IDs from one
/// generator never repeat or go backwards.
/// </para>
/// <para>
/// Two generators with the same instance number (a misconfiguration) can collide. Writes that must be
/// unique use insert-if-absent, so such a collision fails visibly rather than overwriting.
/// </para>
/// </remarks>
public sealed class QxIdGenerator : IQxIdGenerator
{
    private const int RandomSequenceCeiling = (QxId.MaxSequence + 1) / 2;

    private readonly TimeProvider _timeProvider;
    private readonly int _instance;
    private readonly Lock _gate = new();
    private long _lastMilliseconds = -1;
    private int _lastSequence;

    /// <summary>Creates a generator for one instance.</summary>
    public QxIdGenerator(TimeProvider timeProvider, QxIdGeneratorOptions options)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        _timeProvider = timeProvider;
        _instance = options.InstanceId;
    }

    /// <summary>The instance number written into every ID.</summary>
    public int Instance => _instance;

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
            else if (_lastSequence < QxId.MaxSequence)
            {
                _lastSequence++;
            }
            else
            {
                _lastMilliseconds++;
                _lastSequence = 0;
            }

            return QxId.Create(_lastMilliseconds, _instance, _lastSequence);
        }
    }
}
