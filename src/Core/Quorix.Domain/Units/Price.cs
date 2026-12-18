// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Units;

/// <summary>
/// A price in integer micro-units (millionths) of the instrument's currency. Prices may be negative
/// (spreads, some futures), so no sign is enforced. Never store a price as a floating-point number.
/// </summary>
public readonly record struct Price(long Micros) : IComparable<Price>
{
    /// <summary>Converts a decimal price; fails when it has more than six decimal places or overflows.</summary>
    public static bool TryFromDecimal(decimal value, out Price price)
    {
        bool ok = MicroUnits.TryFromDecimal(value, out long micros);
        price = new Price(micros);
        return ok;
    }

    /// <summary>Converts a decimal price.</summary>
    /// <exception cref="ArgumentException">The value has more than six decimal places or overflows.</exception>
    public static Price FromDecimal(decimal value) =>
        TryFromDecimal(value, out Price price)
            ? price
            : throw new ArgumentException("A price has at most six decimal places.", nameof(value));

    /// <summary>The price as a decimal.</summary>
    public decimal ToDecimal() => MicroUnits.ToDecimal(Micros);

    /// <summary>The same number as a claim metric value, for price claims.</summary>
    public MetricValue AsMetric() => new(Micros);

    public int CompareTo(Price other) => Micros.CompareTo(other.Micros);

    public static bool operator <(Price left, Price right) => left.Micros < right.Micros;

    public static bool operator <=(Price left, Price right) => left.Micros <= right.Micros;

    public static bool operator >(Price left, Price right) => left.Micros > right.Micros;

    public static bool operator >=(Price left, Price right) => left.Micros >= right.Micros;

    public override string ToString() => ToDecimal().ToString(System.Globalization.CultureInfo.InvariantCulture);
}
