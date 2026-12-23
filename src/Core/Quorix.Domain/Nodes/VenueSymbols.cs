// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Quorix.Domain.Nodes;

/// <summary>
/// The symbols of every market but the token chains (<see cref="TokenChains"/>), each in one canonical spelling:
/// <see cref="InstrumentRef"/> cannot hold another, so <c>BRK.B</c>, <c>BRK-B</c> and <c>BRK/B</c> are one key wherever a
/// symbol is sent. The canonical spelling is part of every storage key and page address, so changing it moves data.
/// </summary>
/// <remarks>
/// By default a symbol is letters, digits and <c>&amp;</c> (<c>M&amp;M</c>), in parts joined by one of <c>. - _ /</c>, and the
/// canonical separator is a dot. The tables hold only the markets that differ. The spellings of a US preferred share
/// that differ in more than the separator (<c>BAC.PRL</c>, <c>BAC-L</c>) are not reconciled.
/// </remarks>
public static class VenueSymbols
{
    private const char DefaultSeparator = '.';

    // Markets that write the separator another way.
    private static readonly FrozenDictionary<string, char> Separators = new Dictionary<string, char>
    {
        ["CRYPTO"] = '-', // BTC-USD
        ["ECB"] = '-', // EUR-USD
        ["FX"] = '/', // EUR/USD
        ["NSE"] = '-', // BAJAJ-AUTO
        ["SET"] = '-', // PTT-R
        ["IDX"] = '-', // rights and warrants
        ["BCS"] = '-', // SQM-B
        ["STO"] = '-', // VOLV-B
        ["CPH"] = '-', // NOVO-B
    }.ToFrozenDictionary(StringComparer.Ordinal);

    // Markets whose symbol is a code of fixed length that starts with a digit. Zeros in front are often dropped (700 for
    // 00700), so a shorter number is filled up; a company's short name there is not its symbol.
    private static readonly FrozenDictionary<string, int> CodeLengths = new Dictionary<string, int>
    {
        ["BSE"] = 6, // 500325
        ["HKEX"] = 5, // 00700
        ["KOSDAQ"] = 6, // 035720
        ["KRX"] = 6, // 005930
        ["SSE"] = 6, // 600519
        ["SZSE"] = 6, // 000001
    }.ToFrozenDictionary(StringComparer.Ordinal);

    // Markets that fill a short symbol up with a dot at the end: RR. and RR are both Rolls-Royce.
    private static readonly FrozenSet<string> DotPadded = FrozenSet.ToFrozenSet(["LSE"], StringComparer.Ordinal);

    // Markets that write a space between a share's name and its series. Elsewhere a space is refused.
    private static readonly FrozenSet<string> Spaced = FrozenSet.ToFrozenSet(["BCS", "BMV", "CPH", "HEL", "STO"], StringComparer.Ordinal);

    // The US tape writes preferreds, rights and warrants with a small letter: TpC is an AT&T preferred share, while TPC is
    // another company. Upper-casing such a symbol would name the wrong security, so mixed case is refused.
    private static readonly FrozenSet<string> CaseMatters = FrozenSet.ToFrozenSet(["AMEX", "ARCA", "BATS", "NASDAQ", "NYSE", "OTC"], StringComparer.Ordinal);

    /// <summary>What a market's symbols look like, for a refusal.</summary>
    public static string Help(string market) => CodeLengths.TryGetValue(market, out int length)
        ? $"the exchange's own {length}-character code, which starts with a digit, not the company's short name"
        : "the exchange's symbol: letters, digits and &, with one separator (. - _ or /) between its parts, such as a share class"
            + (CaseMatters.Contains(market) ? ", all in capitals (BAC.PRL for a preferred share, .WS for warrants, .U for units)" : string.Empty);

    /// <summary>
    /// The symbol, and after it the shorter spellings that <see cref="TryCanonical"/> fills up to it: <c>700</c> and
    /// <c>0700</c> for <c>HKEX:00700</c>. For search, where a reader may type any of them; keys hold only the first.
    /// </summary>
    public static IEnumerable<string> Spellings(InstrumentRef instrument)
    {
        string symbol = instrument.Symbol;
        yield return symbol;
        if (!CodeLengths.ContainsKey(instrument.Market) || !symbol.All(char.IsAsciiDigit))
        {
            yield break;
        }

        for (int zeros = 1; zeros < symbol.Length && symbol[zeros - 1] == '0'; zeros++)
        {
            yield return symbol[zeros..];
        }
    }

    /// <summary>The canonical spelling of a symbol, in either case, on <paramref name="market"/>, or false when it is no symbol there.</summary>
    public static bool TryCanonical(string market, string symbol, [NotNullWhen(true)] out string? canonical)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        canonical = null;
        if (CaseMatters.Contains(market) && symbol.Any(char.IsAsciiLetterUpper) && symbol.Any(char.IsAsciiLetterLower))
        {
            return false;
        }

        symbol = symbol.ToUpperInvariant();
        if (CodeLengths.TryGetValue(market, out int length))
        {
            if (symbol.Length is 0 || symbol.Length > length || !symbol.All(char.IsAsciiLetterOrDigit))
            {
                return false;
            }

            string code = symbol.All(char.IsAsciiDigit) ? symbol.PadLeft(length, '0') : symbol;
            canonical = code.Length == length && char.IsAsciiDigit(code[0]) ? code : null;
            return canonical is not null;
        }

        if (DotPadded.Contains(market) && symbol.EndsWith('.'))
        {
            symbol = symbol[..^1];
        }

        // Mexico marks a company's only series with a star: WALMEX * is WALMEX.
        if (market == "BMV" && symbol.EndsWith('*'))
        {
            symbol = symbol[..^1];
            symbol = symbol.EndsWith(' ') ? symbol[..^1] : symbol;
        }

        char separator = Separators.GetValueOrDefault(market, DefaultSeparator);
        string[] parts = (Spaced.Contains(market) ? symbol.Replace(' ', separator) : symbol).Split('.', '-', '_', '/');
        if (parts.Any(p => p.Length == 0 || !p.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '&')) || !char.IsAsciiLetterOrDigit(symbol[0]))
        {
            return false;
        }

        // Istanbul's trading system adds .E to the shares of its equity market: EREGL.E is EREGL. Once only: a canonical
        // symbol must read back as itself, or a listing could not be found by its own key.
        if (market == "BIST" && parts is [.., _, "E"])
        {
            parts = parts[..^1];
            if (parts is [.., _, "E"])
            {
                return false;
            }
        }

        canonical = string.Join(separator, parts);
        return true;
    }
}
