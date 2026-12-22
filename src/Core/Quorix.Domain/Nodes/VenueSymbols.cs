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

    /// <summary>What a market's symbols look like, for a refusal.</summary>
    public static string Help(string market) => CodeLengths.TryGetValue(market, out int length)
        ? $"the exchange's own {length}-character code, which starts with a digit, not the company's short name"
        : "the exchange's symbol: letters, digits and &, with one separator (. - _ or /) between its parts, such as a share class";

    /// <summary>The canonical spelling of an upper-case symbol on <paramref name="market"/>, or false when it is no symbol there.</summary>
    public static bool TryCanonical(string market, string symbol, [NotNullWhen(true)] out string? canonical)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        canonical = null;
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

        char separator = Separators.GetValueOrDefault(market, DefaultSeparator);
        string[] parts = symbol.Split('.', '-', '_', '/');
        if (parts.Any(p => p.Length == 0 || !p.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '&')) || !char.IsAsciiLetterOrDigit(symbol[0]))
        {
            return false;
        }

        canonical = string.Join(separator, parts);
        return true;
    }
}
