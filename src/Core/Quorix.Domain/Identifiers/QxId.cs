// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Quorix.Domain.Identifiers;

/// <summary>
/// A 64-bit, time-sortable identifier, written as 13 fixed-width Crockford base32 characters so that
/// ordinal string order equals numeric order equals the order of (milliseconds, instance, sequence).
/// </summary>
/// <remarks>
/// <para>Bit layout, most significant first:</para>
/// <list type="bullet">
/// <item><description>48 bits: milliseconds since the Unix epoch.</description></item>
/// <item><description>4 bits: the generating instance (0-14; 15 marks a derived ID), so two instances never produce the same ID in the same millisecond.</description></item>
/// <item><description>12 bits: a per-instance sequence within the millisecond (0-4,095).</description></item>
/// </list>
/// <para>
/// 13 characters carry 65 bits; the top bit is always zero, so the first character is 0-F.
/// Parsing is case-insensitive; <see cref="ToString()"/> always writes upper case.
/// </para>
/// </remarks>
public readonly struct QxId :
    IEquatable<QxId>,
    IComparable<QxId>,
    IComparisonOperators<QxId, QxId, bool>,
    ISpanParsable<QxId>
{
    /// <summary>Characters in the encoded form.</summary>
    public const int EncodedLength = 13;

    /// <summary>Bits used by the instance part.</summary>
    public const int InstanceBits = 4;

    /// <summary>Bits used by the sequence part.</summary>
    public const int SequenceBits = 12;

    /// <summary>The largest instance number.</summary>
    public const int MaxInstance = (1 << InstanceBits) - 1;

    /// <summary>The largest instance number a generator may have: one is kept for <see cref="DerivedInstance"/>.</summary>
    public const int MaxGeneratorInstance = MaxInstance - 1;

    /// <summary>
    /// The instance of IDs computed from what they name instead of generated, so that a repeat computes the same one. No
    /// generator has it any more, so such an ID is never one a generator makes now. It is no proof that an ID was derived:
    /// generators could have this instance before it was kept back, and the IDs they made stay in the record.
    /// </summary>
    public const int DerivedInstance = MaxInstance;

    /// <summary>The largest sequence number within one millisecond and instance.</summary>
    public const int MaxSequence = (1 << SequenceBits) - 1;

    private const int TimestampShift = InstanceBits + SequenceBits;

    /// <summary>The largest timestamp an ID can carry, in milliseconds since the Unix epoch (year 10889).</summary>
    public const long MaxUnixMilliseconds = (1L << 48) - 1;

    private readonly ulong _value;

    /// <summary>Wraps a raw 64-bit value. Every 64-bit value is a valid ID.</summary>
    public QxId(ulong value) => _value = value;

    /// <summary>The raw 64-bit value.</summary>
    public ulong Value => _value;

    /// <summary>Milliseconds since the Unix epoch at which the ID was created.</summary>
    public long UnixMilliseconds => (long)(_value >> TimestampShift);

    /// <summary>The creation time encoded in the ID.</summary>
    public DateTimeOffset Timestamp => DateTimeOffset.FromUnixTimeMilliseconds(UnixMilliseconds);

    /// <summary>The instance that generated the ID (0-14), or <see cref="DerivedInstance"/>.</summary>
    public int Instance => (int)((_value >> SequenceBits) & MaxInstance);

    /// <summary>The sequence part, which orders IDs created by one instance in the same millisecond (0-4,095).</summary>
    public int Sequence => (int)(_value & MaxSequence);

    /// <summary>Builds an ID from a timestamp, an instance number and a sequence number.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The timestamp is before 1970 or after <see cref="MaxUnixMilliseconds"/>, or the instance or sequence is out of range.
    /// </exception>
    public static QxId Create(long unixMilliseconds, int instance, int sequence)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(unixMilliseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unixMilliseconds, MaxUnixMilliseconds);
        ArgumentOutOfRangeException.ThrowIfNegative(instance);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(instance, MaxInstance);
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sequence, MaxSequence);
        return new QxId(((ulong)unixMilliseconds << TimestampShift) | ((ulong)(uint)instance << SequenceBits) | (uint)sequence);
    }

    /// <inheritdoc cref="Create(long, int, int)"/>
    public static QxId Create(DateTimeOffset timestamp, int instance, int sequence) =>
        Create(timestamp.ToUnixTimeMilliseconds(), instance, sequence);

    /// <summary>The smallest ID created at <paramref name="timestamp"/>; useful as an inclusive range bound.</summary>
    public static QxId MinAt(DateTimeOffset timestamp) => Create(timestamp, 0, 0);

    /// <summary>The largest ID created at <paramref name="timestamp"/>; useful as an inclusive range bound.</summary>
    public static QxId MaxAt(DateTimeOffset timestamp) => Create(timestamp, MaxInstance, MaxSequence);

    /// <summary>Writes the 13-character Crockford base32 form.</summary>
    public override string ToString()
    {
        ulong value = _value;
        return string.Create(EncodedLength, value, static (chars, v) =>
        {
            for (int i = EncodedLength - 1; i >= 0; i--)
            {
                chars[i] = CrockfordBase32.Alphabet[(int)(v & 0x1F)];
                v >>= 5;
            }
        });
    }

    /// <summary>Parses the 13-character form.</summary>
    /// <exception cref="FormatException">The text is not a valid ID.</exception>
    public static QxId Parse(string s) => Parse(s, provider: null);

    /// <inheritdoc/>
    public static QxId Parse(string s, IFormatProvider? provider)
    {
        ArgumentNullException.ThrowIfNull(s);
        return Parse(s.AsSpan(), provider);
    }

    /// <inheritdoc/>
    public static QxId Parse(ReadOnlySpan<char> s, IFormatProvider? provider) =>
        TryParse(s, out QxId id)
            ? id
            : throw new FormatException("An ID is 13 Crockford base32 characters (0-9 and A-Z without I, L, O, U) starting with 0-F.");

    /// <summary>Parses the 13-character form; returns false for anything else.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out QxId result) =>
        TryParse(s.AsSpan(), out result);

    /// <inheritdoc/>
    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out QxId result) =>
        TryParse(s.AsSpan(), out result);

    /// <inheritdoc/>
    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out QxId result) =>
        TryParse(s, out result);

    /// <summary>Parses the 13-character form; returns false for anything else.</summary>
    public static bool TryParse(ReadOnlySpan<char> s, out QxId result)
    {
        result = default;
        if (s.Length != EncodedLength)
        {
            return false;
        }

        ulong value = 0;
        for (int i = 0; i < EncodedLength; i++)
        {
            int digit = CrockfordBase32.DigitValue(s[i]);
            if (digit < 0 || (i == 0 && digit > 0xF))
            {
                return false;
            }

            value = (value << 5) | (uint)digit;
        }

        result = new QxId(value);
        return true;
    }

    public bool Equals(QxId other) => _value == other._value;

    public override bool Equals(object? obj) => obj is QxId other && Equals(other);

    public override int GetHashCode() => _value.GetHashCode();

    public int CompareTo(QxId other) => _value.CompareTo(other._value);

    public static bool operator ==(QxId left, QxId right) => left.Equals(right);

    public static bool operator !=(QxId left, QxId right) => !left.Equals(right);

    public static bool operator <(QxId left, QxId right) => left._value < right._value;

    public static bool operator <=(QxId left, QxId right) => left._value <= right._value;

    public static bool operator >(QxId left, QxId right) => left._value > right._value;

    public static bool operator >=(QxId left, QxId right) => left._value >= right._value;
}
