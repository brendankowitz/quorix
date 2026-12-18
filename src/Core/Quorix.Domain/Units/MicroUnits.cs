// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Units;

/// <summary>Conversions between decimals and integer micro-units (millionths).</summary>
internal static class MicroUnits
{
    public const long PerUnit = 1_000_000;

    public static bool TryFromDecimal(decimal value, out long micros)
    {
        micros = 0;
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
