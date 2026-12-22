// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using Quorix.Domain.Nodes;

namespace Quorix.Markets;

/// <summary>
/// The markets agents may propose instruments on: the exchanges below, any other exchange by its ISO 10383 code
/// (<c>X...</c>), and the token chains (<see cref="TokenChains"/>). Most have no resolver, calendar or source here, so
/// claims on them wait for other verification (Amendment A1).
/// </summary>
/// <remarks>
/// Each exchange has one code. Its ISO 10383 codes are listed beside it only so that they are refused with the code to
/// use: two codes for one exchange would let one share be listed twice.
/// </remarks>
public static class OpenMarkets
{
    private const string UsDollar = "USD";

    private static readonly (string Code, string Name, string Currency, string[] IsoCodes)[] Exchanges =
    [
        ("NYSE", "New York Stock Exchange", "USD", ["XNYS"]),
        ("NASDAQ", "Nasdaq", "USD", ["XNAS", "XNGS", "XNMS", "XNCM"]),
        ("AMEX", "NYSE American", "USD", ["XASE"]),
        ("ARCA", "NYSE Arca", "USD", ["ARCX"]),
        ("BATS", "Cboe BZX", "USD", ["XCBO"]),
        ("OTC", "OTC Markets (US)", "USD", ["OTCM"]),
        ("ASX", "Australian Securities Exchange", "AUD", ["XASX"]),
        ("NZX", "New Zealand Exchange", "NZD", ["XNZE"]),
        ("LSE", "London Stock Exchange", "GBP", ["XLON", "AIMX"]),
        ("TSX", "Toronto Stock Exchange", "CAD", ["XTSE"]),
        ("TSXV", "TSX Venture Exchange", "CAD", ["XTSX"]),
        ("CSE", "Canadian Securities Exchange", "CAD", ["XCNQ"]),
        ("NEO", "Cboe Canada", "CAD", ["NEOE"]),
        ("XETRA", "Xetra", "EUR", ["XETR"]),
        ("FRA", "Frankfurt Stock Exchange", "EUR", ["XFRA"]),
        ("EPA", "Euronext Paris", "EUR", ["XPAR"]),
        ("AMS", "Euronext Amsterdam", "EUR", ["XAMS"]),
        ("EBR", "Euronext Brussels", "EUR", ["XBRU"]),
        ("ELI", "Euronext Lisbon", "EUR", ["XLIS"]),
        ("DUB", "Euronext Dublin", "EUR", ["XDUB"]),
        ("MIL", "Euronext Milan", "EUR", ["XMIL", "MTAA"]),
        ("OSL", "Oslo Bors", "NOK", ["XOSL"]),
        ("SIX", "SIX Swiss Exchange", "CHF", ["XSWX"]),
        ("VIE", "Vienna Stock Exchange", "EUR", ["XWBO"]),
        ("BME", "Bolsa de Madrid", "EUR", ["XMAD", "BMEX"]),
        ("STO", "Nasdaq Stockholm", "SEK", ["XSTO"]),
        ("CPH", "Nasdaq Copenhagen", "DKK", ["XCSE"]),
        ("HEL", "Nasdaq Helsinki", "EUR", ["XHEL"]),
        ("ICE", "Nasdaq Iceland", "ISK", ["XICE"]),
        ("WSE", "Warsaw Stock Exchange", "PLN", ["XWAR"]),
        ("PRG", "Prague Stock Exchange", "CZK", ["XPRA"]),
        ("BUD", "Budapest Stock Exchange", "HUF", ["XBUD"]),
        ("ATHEX", "Athens Stock Exchange", "EUR", ["XATH", "ASEX"]),
        ("BVB", "Bucharest Stock Exchange", "RON", ["XBSE"]),
        ("BIST", "Borsa Istanbul", "TRY", ["XIST"]),
        ("TASE", "Tel Aviv Stock Exchange", "ILS", ["XTAE"]),
        ("JSE", "Johannesburg Stock Exchange", "ZAR", ["XJSE"]),
        ("EGX", "Egyptian Exchange", "EGP", ["XCAI"]),
        ("NGX", "Nigerian Exchange", "NGN", ["XNSA"]),
        ("NBO", "Nairobi Securities Exchange", "KES", ["XNAI"]),
        ("TADAWUL", "Saudi Exchange", "SAR", ["XSAU"]),
        ("DFM", "Dubai Financial Market", "AED", ["XDFM"]),
        ("ADX", "Abu Dhabi Securities Exchange", "AED", ["XADS"]),
        ("QSE", "Qatar Stock Exchange", "QAR", ["DSMD"]),
        ("KSE", "Kuwait Stock Exchange", "KWD", ["XKUW"]),
        ("NSE", "National Stock Exchange of India", "INR", ["XNSE"]),
        ("BSE", "BSE India", "INR", ["XBOM"]),
        ("TSE", "Tokyo Stock Exchange", "JPY", ["XTKS", "XJPX"]),
        ("HKEX", "Hong Kong Stock Exchange", "HKD", ["XHKG"]),
        ("SSE", "Shanghai Stock Exchange", "CNY", ["XSHG"]),
        ("SZSE", "Shenzhen Stock Exchange", "CNY", ["XSHE"]),
        ("KRX", "Korea Exchange", "KRW", ["XKRX"]),
        ("KOSDAQ", "KOSDAQ", "KRW", ["XKOS"]),
        ("TWSE", "Taiwan Stock Exchange", "TWD", ["XTAI"]),
        ("TPEX", "Taipei Exchange", "TWD", ["ROCO"]),
        ("SGX", "Singapore Exchange", "SGD", ["XSES"]),
        ("MYX", "Bursa Malaysia", "MYR", ["XKLS"]),
        ("SET", "Stock Exchange of Thailand", "THB", ["XBKK"]),
        ("IDX", "Indonesia Stock Exchange", "IDR", ["XIDX"]),
        ("PSE", "Philippine Stock Exchange", "PHP", ["XPHS"]),
        ("HOSE", "Ho Chi Minh Stock Exchange", "VND", ["XSTC"]),
        ("HNX", "Hanoi Stock Exchange", "VND", ["HSTC"]),
        ("B3", "B3 Brasil Bolsa Balcao", "BRL", ["BVMF"]),
        ("BMV", "Mexican Stock Exchange", "MXN", ["XMEX"]),
        ("BCS", "Santiago Stock Exchange", "CLP", ["XSGO"]),
        ("BVC", "Colombia Stock Exchange", "COP", ["XBOG"]),
        ("BYMA", "Buenos Aires Stock Exchange", "ARS", ["XBUE"]),
        ("BVL", "Lima Stock Exchange", "PEN", ["XLIM"]),
    ];

    private static readonly FrozenDictionary<string, string> CodeByIsoCode =
        Exchanges.SelectMany(e => e.IsoCodes.Select(iso => (iso, e.Code))).ToFrozenDictionary(p => p.iso, p => p.Code, StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, OpenMarket> Known =
        Exchanges.Select(e => new OpenMarket(e.Code, e.Name, e.Currency, FixedCurrency: e.Currency == UsDollar))
            .Concat(TokenChains.Codes.Select(c => new OpenMarket(c, $"Tokens on {c[0]}{c[1..].ToLowerInvariant()}", UsDollar, FixedCurrency: true, IsChain: true)))
            .ToFrozenDictionary(m => m.Code, StringComparer.Ordinal);

    /// <summary>The listed exchanges' codes, in code order; another exchange is named by its ISO code.</summary>
    public static IReadOnlyList<string> ExchangeCodes { get; } = [.. Exchanges.Select(e => e.Code).Order(StringComparer.Ordinal)];

    /// <summary>The market with this code, or null when nothing can be proposed there.</summary>
    public static OpenMarket? Find(string? code) =>
        code is null ? null
        : Known.TryGetValue(code, out OpenMarket? known) ? known
        : IsOtherIsoCode(code) ? new OpenMarket(code, $"Exchange {code} (ISO code, not checked)", Currency: null)
        : null;

    /// <summary>The code to use for an exchange named by its ISO code (<c>ASX</c> for <c>XASX</c>), or null when <paramref name="code"/> is no such alias.</summary>
    public static string? CodeForIso(string? code) => code is not null && CodeByIsoCode.TryGetValue(code, out string? canonical) ? canonical : null;

    /// <summary>
    /// How claims on a market with no resolver are dated: every day counts, and a claim closes at 00:00 UTC after its
    /// date. Each exchange's close falls on its own UTC date, so the claim covers that day's close without a calendar.
    /// It has no source, benchmark or fundamentals, so it takes price, return and text claims and resolves none.
    /// </summary>
    public static IMarketResolver Unresolved(OpenMarket market)
    {
        ArgumentNullException.ThrowIfNull(market);
        return new MarketResolver(market.Code, ResolutionMode.FixedUtc, SessionCalendar.RoundTheClock(), priceSource: null, FixedBenchmark.None, fundamentals: null);
    }

    private static bool IsOtherIsoCode(string code) =>
        code is ['X', _, _, _]
        && code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c))
        && !CodeByIsoCode.ContainsKey(code);
}
