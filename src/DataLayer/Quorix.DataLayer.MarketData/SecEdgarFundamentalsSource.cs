// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Net;
using System.Text.Json;
using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// US company fundamentals from SEC EDGAR's XBRL company facts (A1 section 2, <c>sec-edgar</c>). A claim's value is
/// the one first reported for its fiscal year in a 10-K, so a later restatement never changes a verdict.
/// </summary>
/// <remarks>
/// <para>
/// <b>Which value.</b> For each metric the source reads the us-gaap concepts below, in priority order, in the metric's
/// unit (USD; USD per share for earnings per share). The company's annual filings lead: the claim's fiscal year is the
/// latest period of report on or before its date, and its value comes only from the original 10-K for that period, so
/// a later restatement never changes a verdict. A result is official only when the filing history is unambiguous, and
/// otherwise the claim stays pending (<see cref="EdgarAnnualResults"/>). A value outside the range a metric can hold is
/// a <see cref="MarketDataException"/>, not a missing year.
/// </para>
/// <para>
/// <b>When a result was public.</b> From the company's submissions list: the earliest of its 10-K's acceptance and
/// every results announcement (an 8-K with item 2.02) accepted after the year ended, each taken at its acceptance or
/// from the start (US Eastern) of its report date, whichever is earlier (<see cref="Submissions.PublicAt"/>). Press
/// releases precede the 10-K by weeks and companies furnish them under item 2.02; an 8-K's report date is the date of
/// the earliest event it reports, so a release filed days late still counts from the day it was made. A release never
/// furnished to the SEC is not seen. Where the date cannot be known, the result is taken as public from the year's end
/// (<see cref="FundamentalsPoint.PublicFrom"/>), so it is never scored on a thesis accepted after it. A release made
/// before acceptance but furnished after the read is not on the list yet: the resolver scores a result only once such
/// an 8-K must be listed (<see cref="FundamentalsRule.ScoredFrom"/>).
/// </para>
/// <para>
/// <b>Identity.</b> The ticker map names each company's exchange (<c>company_tickers_exchange.json</c>); an instrument
/// is identified only when its market and symbol both match, so <c>NYSE:AAPL</c> is not Apple. A ticker listed for two
/// companies on the same exchange is ambiguous and not identified. The issuer is the CIK (<c>CIK0000021344</c>), bound
/// to a thesis version near its acceptance, from a ticker map loaded no earlier than the acceptance (an older cached map
/// is loaded again, and a failed load fails the look); reads go by the bound CIK, never by today's ticker map.
/// </para>
/// <para>
/// <b>Fair access.</b> Every request carries the configured <c>User-Agent</c>, requests are spaced to
/// <see cref="SecEdgarOptions.MaxRequestsPerSecond"/>, and the ticker map and each company's facts are cached for an
/// hour, as is each company's submissions list. An instrument the ticker map does not name is not covered
/// (<see cref="IdentifyAsync"/> returns null); a company it names with no facts yet, no US-GAAP facts, or none of the
/// metric's concepts in its unit has not reported the metric, so its claims wait (a reading with no point). A response that does not parse is a
/// <see cref="MarketDataException"/>, naming the issuer as its <see cref="MarketDataException.Subject"/> when it is one
/// company's facts or filings; a failed request is an <see cref="HttpRequestException"/>.
/// </para>
/// </remarks>
public sealed class SecEdgarFundamentalsSource : IFundamentalsSource
{
    /// <summary>The fewest days from a fiscal year's start to its end for it to be read as a year (52/53-week years are 363 or 370).</summary>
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

    // Revenue outside contracts with customers, as large filers tag it in their 10-Ks (General Motors and Alphabet report
    // RevenueNotFromContractWithCustomer; Realty Income, Caterpillar and the banks lease income; JPMorgan Chase and Bank
    // of America interest income). Any of them in the deciding filing means contract revenue may not be the total.
    private static readonly string[] RevenueBlockers =
    [
        "RevenueNotFromContractWithCustomer", "LeaseIncome", "OperatingLeaseLeaseIncome", "OperatingLeaseVariableLeaseIncome",
        "SalesTypeAndDirectFinancingLeasesLeaseIncome", "InterestAndDividendIncomeOperating", "InterestIncomeOperating",
    ];

    // Each metric's concepts, highest priority first; priority applies only within the filing that decides a year. Each
    // has one meaning, stated in the Markets README and the agents' guide:
    // - revenue: total revenue as reported (Revenues, which includes revenue not from contracts with customers, such as
    //   lease or interest income). Many large filers (Apple, Microsoft, Ford) tag only revenue from contracts with
    //   customers, which is then their total, so it counts (net of sales taxes, then the older SalesRevenueNet, then
    //   including sales taxes) only when the deciding filing reports no Revenues and none of the revenue components
    //   outside contracts with customers (RevenueBlockers); otherwise the claim is not settled;
    // - net_income: net income attributable to the parent (NetIncomeLoss), excluding noncontrolling interests;
    // - operating_income: operating income or loss as reported (OperatingIncomeLoss);
    // - eps_diluted: diluted earnings per share on total net income (EarningsPerShareDiluted), discontinued operations
    //   included, not the continuing-operations figure; else the one figure a company with no dilutive securities
    //   reports for both (EarningsPerShareBasicAndDiluted), which is its diluted earnings per share.
    private static readonly Dictionary<string, Metric> Metrics = new(StringComparer.Ordinal)
    {
        [FundamentalsMetrics.Revenue] = new("USD", ["Revenues", "RevenueFromContractWithCustomerExcludingAssessedTax", "SalesRevenueNet", "RevenueFromContractWithCustomerIncludingAssessedTax"], RevenueBlockers),
        [FundamentalsMetrics.NetIncome] = new("USD", ["NetIncomeLoss"], []),
        [FundamentalsMetrics.OperatingIncome] = new("USD", ["OperatingIncomeLoss"], []),
        [FundamentalsMetrics.EpsDiluted] = new("USD/shares", ["EarningsPerShareDiluted", "EarningsPerShareBasicAndDiluted"], []),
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

    public async Task<string?> IdentifyAsync(InstrumentRef instrument, DateTimeOffset notBefore, CancellationToken cancellationToken)
    {
        if (!Enabled || !Exchanges.TryGetValue(instrument.Market, out string? exchange))
        {
            return null;
        }

        // A map loaded before the thesis was accepted may name the ticker's previous company: load it again (once for
        // every thesis accepted before the new load). If that fails, the look fails; the older map is never used.
        IReadOnlyDictionary<(string Exchange, string Ticker), int> ciks = await _tickers.GetAsync(string.Empty, () => LoadTickersAsync(cancellationToken), notBefore);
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
            || !Metrics.TryGetValue(metric, out Metric? wanted)
            || !TryParseIssuer(issuer, out int cik))
        {
            return null;
        }

        // A company EDGAR named in its ticker map but with no company facts yet, or none for the metric, may simply not
        // have filed its first annual report: its result is not yet available, not uncovered, so its claims are looked at
        // daily through the late-check window.
        if (await _facts.GetAsync(cik, () => LoadFactsAsync(cik, cancellationToken)) is not { } facts
            || !wanted.Concepts.Any(c => facts.Concepts.ContainsKey((c, wanted.Unit))))
        {
            return EdgarAnnualResults.Pending;
        }

        Submissions filings = await _submissions.GetAsync(cik, () => LoadSubmissionsAsync(cik, cancellationToken));
        return EdgarAnnualResults.Read(facts, wanted, filings, deadline);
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

    // EDGAR writes share classes with a hyphen (BRK-B); exchanges often use a dot.
    internal static string EdgarTicker(string symbol) => symbol.Replace('.', '-').ToUpperInvariant();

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
            return ParseFacts(await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken), cik);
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
            // No list: no annual filing is known, so no claim settles.
            return Submissions.None;
        }

        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            return ParseSubmissions(await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken), cik);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException)
        {
            throw new MarketDataException($"EDGAR's submissions for CIK {cik} did not parse.", exception);
        }
    }

    // {"filings": {"recent": {"accessionNumber": [...], "filingDate": [...], "reportDate": [...], "acceptanceDateTime":
    // [...], "form": [...], "items": [...]}}}: parallel arrays, newest first. Only the recent list is read (at least the
    // last year's filings); older pages are not fetched, so a period of report before it is not settled.
    internal static Submissions ParseSubmissions(JsonDocument document, int cik)
    {
        using (document)
        {
            RequireCompany(document.RootElement, cik, "submissions");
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

            List<AnnualFiling> annual = [];
            List<Announcement> announcements = [];
            DateOnly? earliest = null;
            for (int i = 0; i < accessions.Length; i++)
            {
                DateOnly day = Date(filed[i]);
                earliest = earliest is { } e && e < day ? e : day;
                // EDGAR writes the acceptance time in UTC ("2025-02-11T11:59:06.000Z").
                DateTimeOffset at = DateTimeOffset.Parse(accepted[i].GetString() ?? throw new FormatException("A filing has no acceptance time."), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                string accession = accessions[i].GetString() ?? throw new FormatException("A filing has no accession number.");
                // A filing whose form is not named could be an annual report the selection would miss, letting an
                // older year decide, so the list is malformed rather than read without it.
                string form = forms[i].GetString() is { Length: > 0 } named ? named : throw new FormatException("A filing has no form.");
                // Read only for the filings used, so another form's report date cannot fail the list.
                DateOnly? ReportDate() => reported[i].GetString() is { Length: > 0 } text ? DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
                if (form.StartsWith("10-K", StringComparison.Ordinal))
                {
                    // Every annual form (10-K, 10-KT, their amendments and older variants); only an original 10-K decides.
                    annual.Add(new AnnualFiling(accession, form, ReportDate(), day, at));
                }
                else if (form is "8-K" or "8-K/A" && (items[i].GetString() ?? string.Empty).Split(',', StringSplitOptions.TrimEntries).Contains("2.02"))
                {
                    // An 8-K's report date is its cover's "date of earliest event reported": for item 2.02 the day the
                    // results were released, which can be days before the filing. Absent, the day is unknown.
                    announcements.Add(new Announcement(at, ReportDate() is { } eventDay ? StartOfEasternDay(eventDay) : null));
                }
            }

            return new Submissions(earliest, annual, announcements);
        }
    }

    // The document must be the company asked for: its "cik" is that CIK, a number in company facts (21344) and ten
    // zero-padded digits in submissions ("0000021344"). A missing or other CIK is that company's malformed data, so a
    // misrouted answer can never decide its claims.
    private static void RequireCompany(JsonElement root, int cik, string document)
    {
        bool matches = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("cik", out JsonElement value)
            && (value.ValueKind == JsonValueKind.Number
                ? value.TryGetInt64(out long number) && number == cik
                : value.ValueKind == JsonValueKind.String
                    && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long text) && text == cik);
        if (!matches)
        {
            throw new MarketDataException($"EDGAR's {document} answered for another company than CIK {cik}.");
        }
    }

    // Keeps only the concepts and units the metrics read; the rest of a multi-megabyte document is dropped.
    internal static CompanyFacts ParseFacts(JsonDocument document, int cik)
    {
        using (document)
        {
            RequireCompany(document.RootElement, cik, "company facts");
            Dictionary<(string, string), IReadOnlyList<Fact>> concepts = [];
            JsonElement all = document.RootElement.GetProperty("facts");
            if (!all.TryGetProperty("us-gaap", out JsonElement gaap))
            {
                // A filer that reports no US-GAAP facts (a fund, a foreign filer) has none of the metrics' concepts, so its
                // claims wait as for a company that has not reported the metric (ReadAsync), within the late-check window.
                return new CompanyFacts(concepts);
            }

            foreach (Metric metric in Metrics.Values)
            {
                foreach (string name in metric.Concepts.Concat(metric.Blockers))
                {
                    if (gaap.TryGetProperty(name, out JsonElement concept)
                        && concept.TryGetProperty("units", out JsonElement units)
                        && units.TryGetProperty(metric.Unit, out JsonElement rows))
                    {
                        concepts[(name, metric.Unit)] = [.. rows.EnumerateArray().Select(ParseFact)];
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
        row.GetProperty("accn").GetString() ?? throw new FormatException("A fact has no accession number."));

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

    /// <summary>A results announcement (8-K item 2.02): when it was accepted, and the start of its event day (US Eastern), or null when it has no report date.</summary>
    internal sealed record Announcement(DateTimeOffset Accepted, DateTimeOffset? EventDay);

    /// <summary>A metric's unit, its concepts (highest priority first), and the concepts whose presence in the deciding filing stops a fallback concept from counting.</summary>
    internal sealed record Metric(string Unit, string[] Concepts, string[] Blockers);

    /// <summary>An annual-form filing (10-K, 10-KT and their amendments): its period of report (null when it has none), filing day and acceptance time.</summary>
    internal sealed record AnnualFiling(string Accession, string Form, DateOnly? ReportDate, DateOnly Filed, DateTimeOffset Accepted);

    /// <summary>A company's recent filings: its annual filings and its results announcements.</summary>
    /// <param name="Earliest">The filing date of the oldest filing listed, or null when none is.</param>
    /// <param name="Annual">The annual-form filings, in any order.</param>
    /// <param name="Announcements">The results announcements (8-K item 2.02), in any order.</param>
    internal sealed record Submissions(DateOnly? Earliest, IReadOnlyList<AnnualFiling> Annual, IReadOnlyList<Announcement> Announcements)
    {
        public static Submissions None { get; } = new(null, [], []);

        /// <summary>
        /// When the result of the year ending <paramref name="yearEnd"/>, first reported in a 10-K accepted at
        /// <paramref name="tenK"/>, became public: the earliest of that 10-K's acceptance and every results
        /// announcement accepted after the year ended, each at its acceptance or from the start of its event day (US
        /// Eastern), whichever came first, but never before the year's end. Null (public from the year's end) when the
        /// list does not reach back to the year's end, as an announcement may be missing
        /// from it, and when an announcement accepted after the year ended and no later than the 10-K has no report
        /// date, as it may have been made any day before it was filed. An announcement first filed after the 10-K
        /// without a report date is not counted: that is an accepted limit.
        /// </summary>
        public DateTimeOffset? PublicAt(DateOnly yearEnd, DateTimeOffset tenK)
        {
            if (Earliest is not { } earliest || earliest > yearEnd)
            {
                return null;
            }

            DateTimeOffset yearEnded = new(yearEnd.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            DateTimeOffset afterYearEnd = yearEnded.AddDays(1);
            DateTimeOffset publicAt = tenK;
            foreach (Announcement announcement in Announcements.Where(a => a.Accepted >= afterYearEnd))
            {
                if (announcement.EventDay is { } eventDay)
                {
                    publicAt = Min(publicAt, Max(Min(announcement.Accepted, eventDay), yearEnded));
                }
                else if (announcement.Accepted <= tenK)
                {
                    return null;
                }
            }

            return publicAt;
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
    internal sealed record Fact(DateOnly? Start, DateOnly End, decimal Value, string Accession);
}
