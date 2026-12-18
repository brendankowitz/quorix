// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Markets;

/// <summary>
/// Reads <c>date,close</c> files (ISO dates, invariant-culture decimals) into closes for
/// <see cref="InMemoryPriceSource"/>. A date becomes that session's close instant, so a row on a weekend
/// or holiday is an error. For a round-the-clock market a row dated D is the D 00:00 UTC mark, the close of the D-1 daily candle. Blank lines, <c>#</c> comments and one <c>date,close</c> header line are skipped.
/// </summary>
public static class CsvPriceReader
{
    /// <summary>Parses CSV text; never throws for bad content, reports it in <see cref="CsvParseResult.Errors"/>.</summary>
    public static CsvParseResult Parse(string csv, IMarketCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(csv);
        ArgumentNullException.ThrowIfNull(calendar);
        List<PriceObservation> closes = [];
        List<string> errors = [];
        HashSet<DateOnly> seen = [];
        string[] lines = csv.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            int number = i + 1;
            if (line.Length == 0 || line[0] == '#' || (closes.Count == 0 && errors.Count == 0 && IsHeader(line)))
            {
                continue;
            }

            string[] cells = line.Split(',');
            if (cells.Length != 2)
            {
                errors.Add($"Line {number}: expected 'date,close' with two values but found {cells.Length}.");
                continue;
            }

            if (!DateOnly.TryParseExact(cells[0].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
            {
                errors.Add($"Line {number}: '{cells[0].Trim()}' is not a date; write it as yyyy-MM-dd.");
                continue;
            }

            if (!decimal.TryParse(cells[1].Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
                || value <= 0
                || !Price.TryFromDecimal(value, out Price price))
            {
                errors.Add($"Line {number}: '{cells[1].Trim()}' is not a usable close; write a positive number with at most six decimal places and a '.' decimal point.");
                continue;
            }

            if (!seen.Add(date))
            {
                errors.Add($"Line {number}: {date:yyyy-MM-dd} appears more than once; keep one close per day.");
                continue;
            }

            bool covered = !(date < calendar.CoverageFrom || date > calendar.CoverageTo);
            if (!covered)
            {
                errors.Add($"Line {number}: {date:yyyy-MM-dd} is outside the calendar's data ({calendar.CoverageFrom:yyyy-MM-dd} to {calendar.CoverageTo:yyyy-MM-dd}).");
                continue;
            }

            if (!calendar.IsSessionDay(date))
            {
                errors.Add($"Line {number}: {date:yyyy-MM-dd} is not a trading day in this market; remove the row.");
                continue;
            }

            closes.Add(new PriceObservation(calendar.SessionClose(date), price));
        }

        closes.Sort((a, b) => a.At.CompareTo(b.At));
        return new CsvParseResult(closes, errors);
    }

    /// <summary>Reads and parses a file.</summary>
    public static async Task<CsvParseResult> ParseFileAsync(string path, IMarketCalendar calendar, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(await File.ReadAllTextAsync(path, cancellationToken), calendar);
    }

    private static bool IsHeader(string line) =>
        string.Equals(line.Replace(" ", string.Empty, StringComparison.Ordinal), "date,close", StringComparison.OrdinalIgnoreCase);
}
