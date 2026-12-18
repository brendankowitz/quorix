// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.Domain.Nodes;

/// <summary>
/// An instrument key, <c>market:symbol</c>, for example <c>NYSE:KO</c> or <c>CRYPTO:BTC-USD</c>.
/// Both parts are upper case; parsing upper-cases its input.
/// </summary>
public readonly record struct InstrumentRef
{
    /// <summary>Longest market code.</summary>
    public const int MaxMarketLength = 16;

    /// <summary>Longest symbol.</summary>
    public const int MaxSymbolLength = 32;

    private InstrumentRef(string market, string symbol)
    {
        Market = market;
        Symbol = symbol;
    }

    /// <summary>The market code: upper-case letters, digits and underscores.</summary>
    public string Market { get; }

    /// <summary>The symbol: upper-case letters, digits and <c>. - _ /</c>.</summary>
    public string Symbol { get; }

    /// <summary>Builds a reference from its parts.</summary>
    /// <exception cref="ArgumentException">A part is malformed.</exception>
    public static InstrumentRef Create(string market, string symbol) =>
        TryParse($"{market}:{symbol}", out InstrumentRef result)
            ? result
            : throw new ArgumentException($"'{market}:{symbol}' is not an instrument; use MARKET:SYMBOL, for example NYSE:KO.", nameof(symbol));

    /// <summary>Parses <c>market:symbol</c>; returns false for anything else.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out InstrumentRef result)
    {
        result = default;
        int colon = s?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        if (s is null || colon <= 0 || colon == s.Length - 1)
        {
            return false;
        }

        string market = s[..colon].ToUpperInvariant();
        string symbol = s[(colon + 1)..].ToUpperInvariant();
        if (market.Length > MaxMarketLength
            || symbol.Length > MaxSymbolLength
            || !market.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')
            || !symbol.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_' or '/'))
        {
            return false;
        }

        result = new InstrumentRef(market, symbol);
        return true;
    }

    public override string ToString() => $"{Market}:{Symbol}";
}
