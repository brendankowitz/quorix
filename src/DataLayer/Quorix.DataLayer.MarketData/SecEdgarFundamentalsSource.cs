// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
using System.Text.Json;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// US company fundamentals from SEC EDGAR's XBRL company facts (A1 section 2, <c>sec-edgar</c>). A claim's value is
/// the one first reported for its fiscal year in a 10-K, so a later restatement never changes a verdict.
/// </summary>
/// <remarks>
/// <para>
/// <b>Which value.</b> For each metric the source reads the us-gaap concepts below, in priority order, in the metric's
/// unit (USD; USD per share for earnings per share). A fiscal year is an annual (<c>fp</c> FY) fact from a 10-K whose
/// period lasts 350 to 380 days; each 10-K also repeats earlier years, so the fact from the earliest filing for a
/// period end is the one used. Where a company switched concepts (revenue moved to the ASC 606 concept in 2018), each
/// year takes the first concept, in priority order, that reports it.
/// </para>
/// <para>
/// <b>Watermark.</b> Once a 10-K reports the fiscal year ending E, no other fiscal year can end before the next one,
/// which ends at least 364 days later (a 52-week year; calendar years are 365 days). So every fiscal year ending up to
/// the day before E + 364 days is reported, and that is the watermark. A company that shortens its fiscal year (a
/// transition period) breaks the assumption; such periods are under 350 days and are never read as a fiscal year.
/// </para>
/// <para>
/// <b>Fair access.</b> Every request carries the configured <c>User-Agent</c>, requests are spaced to
/// <see cref="SecEdgarOptions.MaxRequestsPerSecond"/>, and the ticker map and each company's facts are cached for an
/// hour. A company EDGAR does not know, one with no facts, or one that reports none of the metric's concepts in its
/// unit is not covered (<see cref="ReadAsync"/> returns null). A response that does not parse is a
/// <see cref="MarketDataException"/>; a failed request is an <see cref="HttpRequestException"/>.
/// </para>
/// </remarks>
public sealed class SecEdgarFundamentalsSource : IFundamentalsSource
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(1);

    private static readonly Dictionary<string, (string Unit, string[] Concepts)> Metrics = new(StringComparer.Ordinal)
    {
        [FundamentalsMetrics.Revenue] = ("USD", ["RevenueFromContractWithCustomerExcludingAssessedTax", "Revenues", "SalesRevenueNet", "RevenueFromContractWithCustomerIncludingAssessedTax"]),
        [FundamentalsMetrics.NetIncome] = ("USD", ["NetIncomeLoss"]),
        [FundamentalsMetrics.OperatingIncome] = ("USD", ["OperatingIncomeLoss"]),
        [FundamentalsMetrics.EpsDiluted] = ("USD/shares", ["EarningsPerShareDiluted"]),
    };

    private readonly HttpClient _http;
    private readonly SecEdgarOptions _options;
    private readonly RequestThrottle _throttle;
    private readonly TimedCache<string, IReadOnlyDictionary<string, int>> _tickers;
    private readonly TimedCache<int, CompanyFacts?> _facts;

    /// <param name="http">The client; the source sets the User-Agent on each request.</param>
    /// <param name="options">The source's settings.</param>
    /// <param name="timeProvider">The clock for the throttle and the cache.</param>
    public SecEdgarFundamentalsSource(HttpClient http, SecEdgarOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _http = http;
        _options = options;
        _throttle = new RequestThrottle(options.MaxRequestsPerSecond, timeProvider);
        _tickers = new(CacheLifetime, timeProvider);
        _facts = new(CacheLifetime, timeProvider);
    }

    public DataSource Source => DataSource.SecEdgar;

    public bool Enabled => _options.IsUsable;

    public bool Supports(string metric) => metric is not null && Metrics.ContainsKey(metric);

    public async Task<FundamentalsReading?> ReadAsync(InstrumentRef instrument, string metric, DateOnly deadline, CancellationToken cancellationToken)
    {
        if (!Enabled || !Metrics.TryGetValue(metric, out (string Unit, string[] Concepts) wanted))
        {
            return null;
        }

        IReadOnlyDictionary<string, int> ciks = await _tickers.GetAsync(string.Empty, () => LoadTickersAsync(cancellationToken));
        if (!ciks.TryGetValue(EdgarTicker(instrument.Symbol), out int cik)
            || await _facts.GetAsync(cik, () => LoadFactsAsync(cik, cancellationToken)) is not { } facts)
        {
            return null;
        }

        List<FundamentalsPoint> years = AnnualPoints(facts, wanted.Unit, wanted.Concepts);
        if (years.Count == 0)
        {
            return null;
        }

        DateOnly latest = years.Max(p => p.FiscalYearEnd);
        DateTimeOffset completeThrough = new DateTimeOffset(latest.AddDays(364).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddTicks(-1);
        return new FundamentalsReading(FundamentalsRule.LatestFiscalYearEndingBy(years, deadline), completeThrough);
    }

    // EDGAR writes share classes with a hyphen (BRK-B); exchanges often use a dot.
    internal static string EdgarTicker(string symbol) => symbol.Replace('.', '-').ToUpperInvariant();

    // One point per fiscal year end: the first concept in priority order that reports it, from its earliest 10-K.
    internal static List<FundamentalsPoint> AnnualPoints(CompanyFacts facts, string unit, string[] concepts)
    {
        Dictionary<DateOnly, FundamentalsPoint> byEnd = [];
        foreach (string concept in concepts)
        {
            if (!facts.Concepts.TryGetValue((concept, unit), out IReadOnlyList<Fact>? reported))
            {
                continue;
            }

            Dictionary<DateOnly, Fact> first = [];
            foreach (Fact fact in reported.Where(IsAnnual))
            {
                if (!first.TryGetValue(fact.End, out Fact? earlier) || fact.Filed < earlier.Filed)
                {
                    first[fact.End] = fact;
                }
            }

            foreach ((DateOnly end, Fact fact) in first)
            {
                if (!byEnd.ContainsKey(end) && MetricValue.TryFromDecimal(fact.Value, out MetricValue value))
                {
                    byEnd[end] = new FundamentalsPoint(end, value, $"EDGAR {fact.Accession} us-gaap:{concept} {fact.Form} fiscal year ended {end:yyyy-MM-dd}");
                }
            }
        }

        return [.. byEnd.Values.OrderBy(p => p.FiscalYearEnd)];
    }

    private static bool IsAnnual(Fact fact) =>
        fact.Form.StartsWith("10-K", StringComparison.Ordinal)
        && fact.FiscalPeriod == "FY"
        && fact.Start is { } start
        && fact.End.DayNumber - start.DayNumber is >= 349 and <= 379;

    private async Task<IReadOnlyDictionary<string, int>> LoadTickersAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await GetAsync(_options.TickersUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            return ParseTickers(await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            throw new MarketDataException("EDGAR's ticker map did not parse.", exception);
        }
    }

    internal static IReadOnlyDictionary<string, int> ParseTickers(JsonDocument document)
    {
        using (document)
        {
            Dictionary<string, int> ciks = new(StringComparer.Ordinal);
            foreach (JsonProperty entry in document.RootElement.EnumerateObject())
            {
                string ticker = entry.Value.GetProperty("ticker").GetString() ?? throw new FormatException("A ticker entry has no ticker.");
                ciks.TryAdd(ticker.ToUpperInvariant(), entry.Value.GetProperty("cik_str").GetInt32());
            }

            return ciks;
        }
    }

    private async Task<CompanyFacts?> LoadFactsAsync(int cik, CancellationToken cancellationToken)
    {
        Uri uri = new(_options.DataUrl, $"api/xbrl/companyfacts/CIK{cik.ToString("D10", CultureInfo.InvariantCulture)}.json");
        using HttpResponseMessage response = await GetAsync(uri, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            return ParseFacts(await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new MarketDataException($"EDGAR's company facts for CIK {cik} did not parse.", exception);
        }
    }

    // Keeps only the concepts and units the metrics read; the rest of a multi-megabyte document is dropped.
    internal static CompanyFacts ParseFacts(JsonDocument document)
    {
        using (document)
        {
            Dictionary<(string, string), IReadOnlyList<Fact>> concepts = [];
            if (!document.RootElement.TryGetProperty("facts", out JsonElement all) || !all.TryGetProperty("us-gaap", out JsonElement gaap))
            {
                return new CompanyFacts(concepts);
            }

            foreach ((string unit, string[] names) in Metrics.Values)
            {
                foreach (string name in names)
                {
                    if (gaap.TryGetProperty(name, out JsonElement concept)
                        && concept.TryGetProperty("units", out JsonElement units)
                        && units.TryGetProperty(unit, out JsonElement rows))
                    {
                        concepts[(name, unit)] = [.. rows.EnumerateArray().Select(ParseFact)];
                    }
                }
            }

            return new CompanyFacts(concepts);
        }
    }

    private static Fact ParseFact(JsonElement row) => new(
        row.TryGetProperty("start", out JsonElement start) ? Date(start) : null,
        Date(row.GetProperty("end")),
        row.GetProperty("val").GetDecimal(),
        row.GetProperty("accn").GetString() ?? throw new FormatException("A fact has no accession number."),
        row.TryGetProperty("fp", out JsonElement fp) ? fp.GetString() : null,
        row.GetProperty("form").GetString() ?? throw new FormatException("A fact has no form."),
        Date(row.GetProperty("filed")));

    private static DateOnly Date(JsonElement value) =>
        DateOnly.ParseExact(value.GetString() ?? throw new FormatException("A date is missing."), "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken cancellationToken)
    {
        await _throttle.WaitAsync(cancellationToken);
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("User-Agent", _options.UserAgent);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>A company's facts for the concepts the metrics read, keyed by concept and unit.</summary>
    internal sealed record CompanyFacts(IReadOnlyDictionary<(string Concept, string Unit), IReadOnlyList<Fact>> Concepts);

    /// <summary>One reported value.</summary>
    internal sealed record Fact(DateOnly? Start, DateOnly End, decimal Value, string Accession, string? FiscalPeriod, string Form, DateOnly Filed);
}
