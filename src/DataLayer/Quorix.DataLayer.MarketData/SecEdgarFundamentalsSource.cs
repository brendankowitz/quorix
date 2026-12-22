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
/// unit (USD; USD per share for earnings per share). A fiscal year is an annual (<c>fp</c> FY) fact from a 10-K or 10-K/A
/// (never a 10-KT transition report) whose
/// period runs <see cref="MinYearDays"/> to <see cref="MaxYearDays"/> days from its start to its end; each 10-K also
/// repeats earlier years, so for each period end the fact from the earliest filing is the one used, whichever concept
/// it was reported under. Concept priority only breaks a tie between facts of the same filing (a company that moved
/// revenue to the ASC 606 concept in 2018 keeps its earlier years' first-reported values).
/// </para>
/// <para>
/// <b>Watermark.</b> Once a 10-K reports the fiscal year ending E, the next fiscal year read as one starts on E + 1 and
/// ends at least <see cref="MinYearDays"/> days after its start, so no unreported year can end before
/// E + 1 + <see cref="MinYearDays"/>. Every fiscal year ending before that day is reported, and the watermark is the
/// end of the day before it (UTC). Years must follow one another: two reported years more than
/// <see cref="MaxYearDays"/> days apart have an unreported year between them, so the watermark stops at the earlier
/// one and a claim whose deadline falls after it waits rather than settle on an older year. A company with a known
/// metric but no 10-K year by the deadline yet has a reading with no point and no watermark, so its claims wait. A
/// company that shortens its fiscal year (a transition period) files a period shorter than <see cref="MinYearDays"/>,
/// which is never read as a fiscal year, so its claims across the change wait too. A value outside the range a metric
/// can hold is a <see cref="MarketDataException"/>, not a missing year.
/// </para>
/// <para>
/// <b>When a result was public.</b> A year's result is public from the earliest of its 10-K's acceptance and the
/// first results announcement (an 8-K with item 2.02) accepted after the year ended, taken at its acceptance or from
/// the start (US Eastern) of its report date, whichever is earlier, all from the company's submissions list. Press
/// releases precede the 10-K by weeks and companies furnish them under item 2.02; an 8-K's report date is the date of
/// the earliest event it reports, so a release filed days late still counts from the day it was made, and a date
/// earlier than the release only makes the result public sooner, never later. A release never furnished to the SEC is
/// not seen. When the list does not reach
/// back to the year's end, or does not name the 10-K, the date is unknown and the result is taken as public from the
/// year's end (<see cref="FundamentalsPoint.PublicFrom"/>), so it is never scored on a thesis accepted after it.
/// </para>
/// <para>
/// <b>Identity.</b> The ticker map names each company's exchange (<c>company_tickers_exchange.json</c>); an instrument
/// is identified only when its market and symbol both match, so <c>NYSE:AAPL</c> is not Apple. A ticker listed for two
/// companies on the same exchange is ambiguous and not identified. The issuer is the CIK (<c>CIK0000021344</c>), bound
/// to a thesis version near its acceptance; reads go by the bound CIK, never by today's ticker map.
/// </para>
/// <para>
/// <b>Fair access.</b> Every request carries the configured <c>User-Agent</c>, requests are spaced to
/// <see cref="SecEdgarOptions.MaxRequestsPerSecond"/>, and the ticker map and each company's facts are cached for an
/// hour, as is each company's submissions list. A company EDGAR does not know, one with no facts, or one that reports
/// none of the metric's concepts in its unit is not covered (<see cref="ReadAsync"/> returns null). A response that does not parse is a
/// <see cref="MarketDataException"/>, naming the issuer as its <see cref="MarketDataException.Subject"/> when it is one
/// company's facts or filings; a failed request is an <see cref="HttpRequestException"/>.
/// </para>
/// </remarks>
public sealed class SecEdgarFundamentalsSource : IFundamentalsSource
{
    /// <summary>The fewest days from a fiscal year's start to its end for it to be read as a year.</summary>
    public const int MinYearDays = 349;

    /// <summary>The most days from a fiscal year's start to its end for it to be read as a year.</summary>
    public const int MaxYearDays = 379;

    // The exchange EDGAR names for each market code.
    private static readonly Dictionary<string, string> Exchanges = new(StringComparer.Ordinal)
    {
        [UsEquityResolver.Nyse] = "NYSE",
        [UsEquityResolver.Nasdaq] = "Nasdaq",
    };

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(1);

    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById(UsEquityCalendar.TimeZoneId);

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
    private readonly TimedCache<string, IReadOnlyDictionary<(string Exchange, string Ticker), int>> _tickers;
    private readonly TimedCache<int, CompanyFacts?> _facts;
    private readonly TimedCache<int, Submissions> _submissions;

    /// <summary>The prefix of an issuer id: <c>CIK</c> and ten digits.</summary>
    public const string IssuerPrefix = "CIK";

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
        _submissions = new(CacheLifetime, timeProvider);
    }

    public DataSource Source => DataSource.SecEdgar;

    public bool Enabled => _options.IsUsable;

    public bool Supports(string metric) => metric is not null && Metrics.ContainsKey(metric);

    public async Task<string?> IdentifyAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        if (!Enabled || !Exchanges.TryGetValue(instrument.Market, out string? exchange))
        {
            return null;
        }

        IReadOnlyDictionary<(string Exchange, string Ticker), int> ciks = await _tickers.GetAsync(string.Empty, () => LoadTickersAsync(cancellationToken));
        return ciks.TryGetValue((exchange, EdgarTicker(instrument.Symbol)), out int cik) && cik > 0 ? Issuer(cik) : null;
    }

    public async Task<FundamentalsReading?> ReadAsync(string issuer, string metric, DateOnly deadline, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadIssuerAsync(issuer, metric, deadline, cancellationToken);
        }
        catch (MarketDataException exception) when (exception.Subject is null)
        {
            // One company's facts or filings did not read: only that issuer's claims wait.
            throw new MarketDataException(exception.Message, exception) { Subject = issuer };
        }
    }

    private async Task<FundamentalsReading?> ReadIssuerAsync(string issuer, string metric, DateOnly deadline, CancellationToken cancellationToken)
    {
        if (!Enabled
            || !Metrics.TryGetValue(metric, out (string Unit, string[] Concepts) wanted)
            || !TryParseIssuer(issuer, out int cik)
            || await _facts.GetAsync(cik, () => LoadFactsAsync(cik, cancellationToken)) is not { } facts
            || !wanted.Concepts.Any(c => facts.Concepts.ContainsKey((c, wanted.Unit))))
        {
            return null;
        }

        List<AnnualPoint> years = AnnualPoints(facts, wanted.Unit, wanted.Concepts);
        int decidingAt = years.FindLastIndex(y => y.Point.FiscalYearEnd <= deadline);
        if (decidingAt < 0)
        {
            // No year by the deadline reported yet (or only years after it, with an unknown gap before them).
            return new FundamentalsReading(null, DateTimeOffset.MinValue);
        }

        // The watermark runs only as far as the years follow one another from the deciding year.
        int runEnd = decidingAt;
        while (runEnd + 1 < years.Count && years[runEnd + 1].Point.FiscalYearEnd.DayNumber - years[runEnd].Point.FiscalYearEnd.DayNumber <= MaxYearDays)
        {
            runEnd++;
        }

        AnnualPoint deciding = years[decidingAt];
        Submissions filings = await _submissions.GetAsync(cik, () => LoadSubmissionsAsync(cik, cancellationToken));
        return new FundamentalsReading(
            deciding.Point with { PublicAt = filings.PublicAt(deciding.Point.FiscalYearEnd, deciding.Accession) },
            CompleteThrough(years[runEnd].Point.FiscalYearEnd));
    }

    /// <summary>The issuer id of a CIK: <c>CIK</c> and ten digits.</summary>
    public static string Issuer(int cik) => IssuerPrefix + cik.ToString("D10", CultureInfo.InvariantCulture);

    internal static bool TryParseIssuer(string? issuer, out int cik)
    {
        cik = 0;
        return issuer is { Length: 13 }
            && issuer.StartsWith(IssuerPrefix, StringComparison.Ordinal)
            && int.TryParse(issuer.AsSpan(IssuerPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out cik)
            && cik > 0;
    }

    /// <summary>The end of the last day on which no fiscal year after the one ending <paramref name="latest"/> can end.</summary>
    internal static DateTimeOffset CompleteThrough(DateOnly latest) =>
        new DateTimeOffset(latest.AddDays(1 + MinYearDays).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddTicks(-1);

    // EDGAR writes share classes with a hyphen (BRK-B); exchanges often use a dot.
    internal static string EdgarTicker(string symbol) => symbol.Replace('.', '-').ToUpperInvariant();

    // One point per fiscal year end: the fact from the earliest 10-K that reported it, under any of the metric's
    // concepts; the concepts' priority order breaks a tie within one filing. A value the metric cannot hold is malformed
    // data, not a missing year: it fails the read rather than let an earlier year decide.
    internal static List<AnnualPoint> AnnualPoints(CompanyFacts facts, string unit, string[] concepts)
    {
        Dictionary<DateOnly, (Fact Fact, int Priority, string Concept)> first = [];
        for (int priority = 0; priority < concepts.Length; priority++)
        {
            if (!facts.Concepts.TryGetValue((concepts[priority], unit), out IReadOnlyList<Fact>? reported))
            {
                continue;
            }

            foreach (Fact fact in reported.Where(IsAnnual))
            {
                if (!first.TryGetValue(fact.End, out (Fact Fact, int Priority, string Concept) earlier)
                    || fact.Filed < earlier.Fact.Filed
                    || (fact.Filed == earlier.Fact.Filed && priority < earlier.Priority))
                {
                    first[fact.End] = (fact, priority, concepts[priority]);
                }
            }
        }

        List<AnnualPoint> points = [];
        foreach ((DateOnly end, (Fact fact, _, string concept)) in first)
        {
            if (!MetricValue.TryFromDecimal(fact.Value, out MetricValue value))
            {
                throw new MarketDataException($"EDGAR's us-gaap:{concept} for the fiscal year ended {end:yyyy-MM-dd} ({fact.Accession}) is outside the range a metric holds.");
            }

            points.Add(new AnnualPoint(new FundamentalsPoint(end, value, $"EDGAR {fact.Accession} us-gaap:{concept} {fact.Form} fiscal year ended {end:yyyy-MM-dd}"), fact.Accession));
        }

        return [.. points.OrderBy(p => p.Point.FiscalYearEnd)];
    }

    private static bool IsAnnual(Fact fact) =>
        // An annual report or its amendment; a transition report (10-KT, 10-KT/A) covers a period that is not a fiscal year.
        fact.Form is "10-K" or "10-K/A"
        && fact.FiscalPeriod == "FY"
        && fact.Start is { } start
        && fact.End.DayNumber - start.DayNumber is >= MinYearDays and <= MaxYearDays;

    private async Task<IReadOnlyDictionary<(string Exchange, string Ticker), int>> LoadTickersAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await GetAsync(_options.TickersUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            return ParseTickers(await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException)
        {
            throw new MarketDataException("EDGAR's ticker map did not parse.", exception);
        }
    }

    // {"fields": ["cik", "name", "ticker", "exchange"], "data": [[320193, "Apple Inc.", "AAPL", "Nasdaq"], ...]}. A
    // ticker two companies share on one exchange maps to 0, which is never a company: it is ambiguous, not covered.
    internal static IReadOnlyDictionary<(string Exchange, string Ticker), int> ParseTickers(JsonDocument document)
    {
        using (document)
        {
            string?[] fields = [.. document.RootElement.GetProperty("fields").EnumerateArray().Select(f => f.GetString())];
            int cikAt = Array.IndexOf(fields, "cik");
            int tickerAt = Array.IndexOf(fields, "ticker");
            int exchangeAt = Array.IndexOf(fields, "exchange");
            if (cikAt < 0 || tickerAt < 0 || exchangeAt < 0)
            {
                throw new FormatException("The ticker map has no cik, ticker or exchange field.");
            }

            Dictionary<(string, string), int> ciks = [];
            foreach (JsonElement entry in document.RootElement.GetProperty("data").EnumerateArray())
            {
                if (entry[exchangeAt].GetString() is not { } exchange || entry[tickerAt].GetString() is not { } ticker)
                {
                    continue;
                }

                (string, string) key = (exchange, ticker.ToUpperInvariant());
                int cik = entry[cikAt].GetInt32();
                ciks[key] = ciks.TryGetValue(key, out int other) && other != cik ? 0 : cik;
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

    private async Task<Submissions> LoadSubmissionsAsync(int cik, CancellationToken cancellationToken)
    {
        Uri uri = new(_options.DataUrl, $"submissions/CIK{cik.ToString("D10", CultureInfo.InvariantCulture)}.json");
        using HttpResponseMessage response = await GetAsync(uri, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // No list: every result's date is unknown, so each is taken as public from its year's end.
            return Submissions.None;
        }

        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            return ParseSubmissions(await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException)
        {
            throw new MarketDataException($"EDGAR's submissions for CIK {cik} did not parse.", exception);
        }
    }

    // {"filings": {"recent": {"accessionNumber": [...], "filingDate": [...], "reportDate": [...], "acceptanceDateTime":
    // [...], "form": [...], "items": [...]}}}: parallel arrays, newest first. Only the recent list is read; older pages are not fetched, so
    // a year before it has an unknown date.
    internal static Submissions ParseSubmissions(JsonDocument document)
    {
        using (document)
        {
            JsonElement recent = document.RootElement.GetProperty("filings").GetProperty("recent");
            JsonElement[] accessions = [.. recent.GetProperty("accessionNumber").EnumerateArray()];
            JsonElement[] filed = [.. recent.GetProperty("filingDate").EnumerateArray()];
            JsonElement[] accepted = [.. recent.GetProperty("acceptanceDateTime").EnumerateArray()];
            JsonElement[] forms = [.. recent.GetProperty("form").EnumerateArray()];
            JsonElement[] items = [.. recent.GetProperty("items").EnumerateArray()];
            JsonElement[] reported = [.. recent.GetProperty("reportDate").EnumerateArray()];
            if (filed.Length != accessions.Length || accepted.Length != accessions.Length || forms.Length != accessions.Length || items.Length != accessions.Length || reported.Length != accessions.Length)
            {
                throw new FormatException("The submissions list's columns differ in length.");
            }

            Dictionary<string, DateTimeOffset> byAccession = new(StringComparer.Ordinal);
            List<Announcement> announcements = [];
            DateOnly? earliest = null;
            for (int i = 0; i < accessions.Length; i++)
            {
                DateOnly day = Date(filed[i]);
                earliest = earliest is { } e && e < day ? e : day;
                // EDGAR writes the acceptance time in UTC ("2025-02-11T11:59:06.000Z").
                DateTimeOffset at = DateTimeOffset.Parse(accepted[i].GetString() ?? throw new FormatException("A filing has no acceptance time."), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                byAccession[accessions[i].GetString() ?? throw new FormatException("A filing has no accession number.")] = at;
                if (forms[i].GetString() is "8-K" or "8-K/A" && (items[i].GetString() ?? string.Empty).Split(',').Contains("2.02"))
                {
                    // An 8-K's report date is its cover's "date of earliest event reported": for item 2.02 the day the
                    // results were released, which can be days before the filing. Absent, the filing date stands in.
                    DateOnly eventDay = reported[i].GetString() is { Length: > 0 } text ? DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture) : day;
                    announcements.Add(new Announcement(at, StartOfEasternDay(eventDay)));
                }
            }

            return new Submissions(earliest, byAccession, [.. announcements.OrderBy(a => a.Accepted)]);
        }
    }

    // Keeps only the concepts and units the metrics read; the rest of a multi-megabyte document is dropped.
    internal static CompanyFacts ParseFacts(JsonDocument document)
    {
        using (document)
        {
            Dictionary<(string, string), IReadOnlyList<Fact>> concepts = [];
            JsonElement all = document.RootElement.GetProperty("facts");
            if (!all.TryGetProperty("us-gaap", out JsonElement gaap))
            {
                // A filer that reports no US-GAAP facts (a fund, a foreign filer) is a company the source does not cover.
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
        // The whole body is read under the client's time-out (ResponseContentRead), so a server that sends headers and
        // then stalls fails as the source, not by holding the job until the platform stops it.
        return await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
    }

    /// <summary>A company's facts for the concepts the metrics read, keyed by concept and unit.</summary>
    internal sealed record CompanyFacts(IReadOnlyDictionary<(string Concept, string Unit), IReadOnlyList<Fact>> Concepts);

    /// <summary>A fiscal year's value with the accession of the 10-K that first reported it.</summary>
    internal sealed record AnnualPoint(FundamentalsPoint Point, string Accession);

    /// <summary>A results announcement (8-K item 2.02): when it was accepted, and the start of its event day (US Eastern).</summary>
    internal sealed record Announcement(DateTimeOffset Accepted, DateTimeOffset EventDay);

    /// <summary>A company's recent filings: when each was accepted, and when each results announcement was.</summary>
    /// <param name="Earliest">The filing date of the oldest filing listed, or null when none is.</param>
    /// <param name="Accepted">Each listed filing's acceptance time, by accession number.</param>
    /// <param name="Announcements">The results announcements (8-K item 2.02), earliest accepted first.</param>
    internal sealed record Submissions(DateOnly? Earliest, IReadOnlyDictionary<string, DateTimeOffset> Accepted, IReadOnlyList<Announcement> Announcements)
    {
        public static Submissions None { get; } = new(null, new Dictionary<string, DateTimeOffset>(), []);

        /// <summary>
        /// When the result of the year ending <paramref name="yearEnd"/>, first reported in the 10-K
        /// <paramref name="accession"/>, became public: the earliest of that 10-K's acceptance, and the first results
        /// announcement accepted after the year ended, at its acceptance or from the start of its event day (US
        /// Eastern), whichever came first, but never before the year's end. Null when the list does not reach back
        /// past the year's end or does not name the 10-K: an announcement may be missing from it.
        /// </summary>
        public DateTimeOffset? PublicAt(DateOnly yearEnd, string accession)
        {
            if (Earliest is not { } earliest || earliest > yearEnd || !Accepted.TryGetValue(accession, out DateTimeOffset tenK))
            {
                return null;
            }

            DateTimeOffset yearEnded = new(yearEnd.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            DateTimeOffset afterYearEnd = yearEnded.AddDays(1);
            DateTimeOffset announced = Announcements.FirstOrDefault(a => a.Accepted >= afterYearEnd) is { } first
                ? Max(Min(first.Accepted, first.EventDay), yearEnded)
                : DateTimeOffset.MaxValue;
            return Min(announced, tenK);
        }
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    // Midnight starting the day in New York, where the results are released, in UTC.
    internal static DateTimeOffset StartOfEasternDay(DateOnly day)
    {
        DateTime midnight = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, Eastern.GetUtcOffset(midnight)).ToUniversalTime();
    }

    /// <summary>One reported value.</summary>
    internal sealed record Fact(DateOnly? Start, DateOnly End, decimal Value, string Accession, string? FiscalPeriod, string Form, DateOnly Filed);
}
