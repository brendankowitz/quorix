// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// The one way the importer writes dates and numbers into text: culture-invariant, Gregorian, so published
/// wording matches the wire values whatever the owner's locale.
/// </summary>
internal static class Invariant
{
    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Minute(DateTimeOffset instant) => instant.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>A decimal without trailing zeros (72.40 is 72.4).</summary>
    public static string Number(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
}
