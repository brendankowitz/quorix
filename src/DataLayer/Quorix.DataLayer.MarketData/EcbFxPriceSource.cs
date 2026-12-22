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
/// <see cref="MarketDataException"/> rather than a value placed on another day. So is a response that does not parse,
/// an empty body included; its <see cref="MarketDataException.Subject"/> is the instrument, so only claims on that rate
/// wait. No data for a range (the API answers 404) is an empty list.
/// </para>
/// <para>
/// Each successful answer is kept for <see cref="CacheLifetime"/>, by currency and query, so the claims of one run that
/// share an instrument and window (and every claim's watermark read) ask the ECB once; a failure is not kept. A stale
/// answer only ever holds a claim back: the resolver reads the watermark first and treats a fixing the closes lack
/// as missing.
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

    /// <summary>How long a successful answer is reused: about one run of the resolution job.</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly EcbFxOptions _options;
    private readonly IMarketCalendar _calendar;
    private readonly TimedCache<(string Currency, string Query), IReadOnlyList<PriceObservation>> _answers;

    public EcbFxPriceSource(HttpClient http, EcbFxOptions options, IMarketCalendar calendar, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(calendar);
        _http = http;
        _options = options;
        _calendar = calendar;
        _answers = new(CacheLifetime, timeProvider ?? TimeProvider.System);
    }

    public DataSource Source => DataSource.EcbFx;

    // A1: the rates are not republished as a series, but a claim's observed rate is shown, unmodified and attributed.
    public PriceLicence Licence { get; } = new(Display: false, Derived: true, Observation: true);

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

        // The latest rate the calendar can date: one published past its coverage (a fixing scheduled ahead) would not
        // parse, and would hold back every claim inside it.
        string query = _calendar.CoverageTo is { } last ? $"endPeriod={last:yyyy-MM-dd}&lastNObservations=1" : "lastNObservations=1";
        IReadOnlyList<PriceObservation> latest = await ReadAsync(currency, query, cancellationToken);
        return latest.Count == 0 ? DateTimeOffset.MinValue : latest.Max(r => r.At);
    }

    // EUR-XXX for a currency the ECB publishes; anything else (a cross, EUR itself) is not an ECB value.
    private static string? Currency(InstrumentRef instrument) =>
        EcbFxResolver.QuoteCurrency(instrument) is { } currency && Currencies.Contains(currency) ? currency : null;

    private Task<IReadOnlyList<PriceObservation>> ReadAsync(string currency, string query, CancellationToken cancellationToken) =>
        _answers.GetAsync((currency, query), () => FetchAsync(currency, query, cancellationToken));

    private async Task<IReadOnlyList<PriceObservation>> FetchAsync(string currency, string query, CancellationToken cancellationToken)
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
        string csv = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            return Parse(csv, _calendar, $"EXR.D.{currency}.EUR.SP00.A");
        }
        catch (MarketDataException exception)
        {
            // One currency's series failed to read: only claims on that rate wait.
            throw new MarketDataException(exception.Message, exception) { Subject = InstrumentRef.Create(EcbFxResolver.MarketCode, "EUR-" + currency).ToString() };
        }
    }

    /// <summary>
    /// The rates in an <c>EXR</c> CSV response for the series <paramref name="key"/>, oldest first, each at its day's
    /// fixing.
    /// </summary>
    /// <exception cref="MarketDataException">The CSV lacks its columns, a row names another series or does not parse, a date has no fixing in the calendar, or a day has more than one rate.</exception>
    internal static IReadOnlyList<PriceObservation> Parse(string csv, IMarketCalendar calendar, string key)
    {
        string[] lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            // No data is a 404; a successful answer without even the header row was cut short or is not the API's.
            throw new MarketDataException("The ECB answered with an empty body.");
        }

        string[] header = lines[0].Split(',');
        int dateColumn = Array.IndexOf(header, "TIME_PERIOD");
        int valueColumn = Array.IndexOf(header, "OBS_VALUE");
        int keyColumn = Array.IndexOf(header, "KEY");
        if (dateColumn < 0 || valueColumn < 0 || keyColumn < 0)
        {
            throw new MarketDataException("The ECB response has no KEY, TIME_PERIOD or OBS_VALUE column.");
        }

        List<PriceObservation> rates = [];
        foreach (string line in lines.Skip(1))
        {
            string[] cells = line.Split(',');
            if (cells.Length <= Math.Max(keyColumn, Math.Max(dateColumn, valueColumn)))
            {
                throw new MarketDataException("An ECB rate row does not parse.");
            }

            // The rate of the series asked for, never another currency's.
            if (cells[keyColumn] != key)
            {
                throw new MarketDataException($"The ECB answered for series '{cells[keyColumn]}', not {key}.");
            }

            if (!DateOnly.TryParseExact(cells[dateColumn], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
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

        // One fixing a day: a day answered twice, even with the same rate, is not the series asked for.
        if (rates.GroupBy(r => r.At).FirstOrDefault(g => g.Count() > 1) is { } repeated)
        {
            throw new MarketDataException($"The ECB answered {key} with more than one rate for the fixing at {repeated.Key:O}.");
        }

        return [.. rates.OrderBy(r => r.At)];
    }
}
