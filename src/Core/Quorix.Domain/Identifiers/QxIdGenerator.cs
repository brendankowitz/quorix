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
    private readonly IInstanceIdSource _instances;
    private readonly Lock _gate = new();
    private long _lastMilliseconds = -1;
    private int _lastSequence;

    /// <summary>Creates a generator for one fixed instance.</summary>
    public QxIdGenerator(TimeProvider timeProvider, QxIdGeneratorOptions options)
        : this(timeProvider, new FixedInstance(options?.InstanceId ?? throw new ArgumentNullException(nameof(options))))
    {
    }

    /// <summary>Creates a generator that asks <paramref name="instances"/> for the instance at every ID.</summary>
    public QxIdGenerator(TimeProvider timeProvider, IInstanceIdSource instances)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(instances);
        _timeProvider = timeProvider;
        _instances = instances;
    }

    /// <exception cref="InstanceUnavailableException">The process holds no instance for the ID's millisecond.</exception>
    /// <exception cref="InvalidOperationException">The source gave an instance no generator may have.</exception>
    /// <remarks>
    /// The timestamp is read and the ID's millisecond chosen under the lock before the instance is asked
    /// for, and the instance must cover that millisecond. A process that stalls anywhere in here therefore
    /// mints with a timestamp inside the lease it checked, never with a later one in a successor's range;
    /// a refused ID leaves the sequence untouched.
    /// </remarks>
    public QxId NewId()
    {
        lock (_gate)
        {
            long now = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            (long milliseconds, int sequence) =
                now > _lastMilliseconds ? (now, Random.Shared.Next(RandomSequenceCeiling))
                : _lastSequence < QxId.MaxSequence ? (_lastMilliseconds, _lastSequence + 1)
                : (_lastMilliseconds + 1, 0);
            if (!_instances.TryGetInstance(DateTimeOffset.FromUnixTimeMilliseconds(milliseconds), out int instance))
            {
                throw new InstanceUnavailableException();
            }

            if (instance is < 0 or > QxId.MaxGeneratorInstance)
            {
                throw new InvalidOperationException($"The source gave instance {instance}; a generator's is 0 to {QxId.MaxGeneratorInstance}.");
            }

            (_lastMilliseconds, _lastSequence) = (milliseconds, sequence);
            return QxId.Create(milliseconds, instance, sequence);
        }
    }

    private sealed class FixedInstance(int instance) : IInstanceIdSource
    {
        public bool TryGetInstance(DateTimeOffset at, out int value)
        {
            value = instance;
            return true;
        }
    }
}
