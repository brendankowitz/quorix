// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Units;

/// <summary>Conversions between decimals and integer micro-units (millionths).</summary>
internal static class MicroUnits
{
    public const long PerUnit = 1_000_000;

    private const decimal MaxWhole = (long.MaxValue / PerUnit) + 1;
    private const decimal MinWhole = (long.MinValue / PerUnit) - 1;

    public static bool TryFromDecimal(decimal value, out long micros)
    {
        micros = 0;

        // Range-check before scaling: value * PerUnit would throw OverflowException near decimal.MaxValue.
        if (value > MaxWhole || value < MinWhole)
        {
            return false;
        }

        decimal scaled = value * PerUnit;
        if (scaled != decimal.Truncate(scaled) || scaled < long.MinValue || scaled > long.MaxValue)
        {
            return false;
        }

        micros = (long)scaled;
        return true;
    }

    public static decimal ToDecimal(long micros) => (decimal)micros / PerUnit;
}
