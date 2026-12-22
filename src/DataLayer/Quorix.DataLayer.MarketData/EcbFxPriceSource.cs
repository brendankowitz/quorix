// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// The ECB's euro foreign exchange reference rates (A1 section 2, <c>ecb-fx</c>), read from the ECB data API's
/// <c>EXR</c> dataflow (daily, spot, average: <c>D.{currency}.EUR.SP00.A</c>) as CSV. Instrument <c>ECB:EUR-USD</c> is
/// the USD rate: US dollars per euro, as published.
/// </summary>
/// <remarks>
/// <para>
/// The licence allows derived use (verdicts) but not display: Quorix shows only the values a claim rests on, with
/// the ECB's attribution, and never serves the rate series (A1 section 2), so reads that show closes leave this source out.
/// Values are kept unmodified: the published decimal becomes micro-units exactly (the ECB publishes at most six
/// significant digits). Each rate is stamped with its day's fixing in <see cref="EcbFxCalendar"/>.
/// </para>
/// <para>
/// A rate dated a day the calendar has no fixing for means the calendar is wrong, and is a
/// <see cref="MarketDataException"/> rather than a value placed on another day. So is a response that does not parse.
/// No data for a range (the API answers 404) is an empty list.
/// </para>
/// </remarks>
public sealed class EcbFxPriceSource : IPriceSource
{
    /// <summary>The currencies the ECB publishes a daily reference rate for.</summary>
    public static IReadOnlySet<string> Currencies { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "USD", "JPY", "CZK", "DKK", "GBP", "HUF", "PLN", "RON", "SEK", "CHF", "ISK", "NOK", "TRY", "AUD", "BRL",
        "CAD", "CNY", "HKD", "IDR", "ILS", "INR", "KRW", "MXN", "MYR", "NZD", "PHP", "SGD", "THB", "ZAR",
    };

    private readonly HttpClient _http;
    private readonly EcbFxOptions _options;
    private readonly IMarketCalendar _calendar;

    public EcbFxPriceSource(HttpClient http, EcbFxOptions options, IMarketCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(calendar);
        _http = http;
        _options = options;
        _calendar = calendar;
    }

    public DataSource Source => DataSource.EcbFx;

    public PriceLicence Licence { get; } = new(Display: false, Derived: true);

    public bool Enabled => _options.Enabled;

    public bool Covers(InstrumentRef instrument) => Currency(instrument) is not null;

    public async Task<IReadOnlyList<PriceObservation>> GetClosesAsync(InstrumentRef instrument, DateTimeOffset first, DateTimeOffset last, CancellationToken cancellationToken)
    {
        if (Currency(instrument) is not { } currency || last < first)
        {
            return [];
        }

        string query = $"startPeriod={_calendar.LocalDate(first):yyyy-MM-dd}&endPeriod={_calendar.LocalDate(last):yyyy-MM-dd}";
        IReadOnlyList<PriceObservation> rates = await ReadAsync(currency, query, cancellationToken);
        return [.. rates.Where(r => r.At >= first && r.At <= last)];
    }

    public async Task<DateTimeOffset> GetDataCompleteThroughAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        if (Currency(instrument) is not { } currency)
        {
            return DateTimeOffset.MinValue;
        }

        IReadOnlyList<PriceObservation> latest = await ReadAsync(currency, "lastNObservations=1", cancellationToken);
        return latest.Count == 0 ? DateTimeOffset.MinValue : latest.Max(r => r.At);
    }

    // EUR-XXX for a currency the ECB publishes; anything else (a cross, EUR itself) is not an ECB value.
    private static string? Currency(InstrumentRef instrument) =>
        instrument.Market == EcbFxResolver.MarketCode
        && instrument.Symbol is { Length: 7 } symbol
        && symbol.StartsWith("EUR-", StringComparison.Ordinal)
        && Currencies.Contains(symbol[4..])
            ? symbol[4..]
            : null;

    private async Task<IReadOnlyList<PriceObservation>> ReadAsync(string currency, string query, CancellationToken cancellationToken)
    {
        Uri uri = new(_options.DataUrl, $"data/EXR/D.{currency}.EUR.SP00.A?{query}&format=csvdata&detail=dataonly");
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", _options.UserAgent);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(cancellationToken), _calendar);
    }

    /// <summary>The rates in an <c>EXR</c> CSV response, oldest first, each at its day's fixing.</summary>
    /// <exception cref="MarketDataException">The CSV lacks its columns, a row does not parse, or a date has no fixing in the calendar.</exception>
    internal static IReadOnlyList<PriceObservation> Parse(string csv, IMarketCalendar calendar)
    {
        string[] lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            return [];
        }

        string[] header = lines[0].Split(',');
        int dateColumn = Array.IndexOf(header, "TIME_PERIOD");
        int valueColumn = Array.IndexOf(header, "OBS_VALUE");
        if (dateColumn < 0 || valueColumn < 0)
        {
            throw new MarketDataException("The ECB response has no TIME_PERIOD or OBS_VALUE column.");
        }

        List<PriceObservation> rates = [];
        foreach (string line in lines.Skip(1))
        {
            string[] cells = line.Split(',');
            if (cells.Length <= Math.Max(dateColumn, valueColumn)
                || !DateOnly.TryParseExact(cells[dateColumn], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
                || !decimal.TryParse(cells[valueColumn], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
                || !Price.TryFromDecimal(value, out Price rate)
                || rate.Micros <= 0)
            {
                throw new MarketDataException("An ECB rate row does not parse.");
            }

            DateTimeOffset at;
            try
            {
                at = calendar.SessionClose(day);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                throw new MarketDataException($"The ECB published a rate for {day:yyyy-MM-dd}, which the ECB calendar has no fixing for; correct the calendar.", exception);
            }

            rates.Add(new PriceObservation(at, rate));
        }

        return [.. rates.OrderBy(r => r.At)];
    }
}
