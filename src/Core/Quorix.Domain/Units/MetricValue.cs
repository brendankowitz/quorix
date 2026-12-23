// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;

namespace Quorix.Domain.Units;

/// <summary>
/// The value of a claim metric in integer micro-units: a price, a return (0.15 = 150,000), a ratio
/// such as normalised ROE, a yield or any other metric a market's resolver supplies.
/// </summary>
public readonly record struct MetricValue(long Micros) : IComparable<MetricValue>
{
    /// <summary>Converts a decimal; fails when it has more than six decimal places or overflows.</summary>
    public static bool TryFromDecimal(decimal value, out MetricValue metric)
    {
        bool ok = MicroUnits.TryFromDecimal(value, out long micros);
        metric = new MetricValue(micros);
        return ok;
    }

    /// <summary>
    /// Reads a decimal number as agents send it, such as <c>-0.15</c>; fails when it is none, has more than six decimal
    /// places or overflows. The places are counted in the text: a decimal rounds digits beyond its own precision away.
    /// </summary>
    public static bool TryParse(string? text, out MetricValue metric)
    {
        metric = default;
        int point = text?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        return (point < 0 || text![(point + 1)..].TrimEnd('0').Length <= 6)
            && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
            && TryFromDecimal(value, out metric);
    }

    /// <summary>Converts a decimal.</summary>
    /// <exception cref="ArgumentException">The value has more than six decimal places or overflows.</exception>
    public static MetricValue FromDecimal(decimal value) =>
        TryFromDecimal(value, out MetricValue metric)
            ? metric
            : throw new ArgumentException("A metric value has at most six decimal places.", nameof(value));

    /// <summary>The value as a decimal.</summary>
    public decimal ToDecimal() => MicroUnits.ToDecimal(Micros);

    public int CompareTo(MetricValue other) => Micros.CompareTo(other.Micros);

    public static bool operator <(MetricValue left, MetricValue right) => left.Micros < right.Micros;

    public static bool operator <=(MetricValue left, MetricValue right) => left.Micros <= right.Micros;

    public static bool operator >(MetricValue left, MetricValue right) => left.Micros > right.Micros;

    public static bool operator >=(MetricValue left, MetricValue right) => left.Micros >= right.Micros;

    public override string ToString() => ToDecimal().ToString(CultureInfo.InvariantCulture);
}
