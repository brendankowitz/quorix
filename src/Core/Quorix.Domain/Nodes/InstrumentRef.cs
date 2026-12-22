// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.Domain.Nodes;

/// <summary>
/// An instrument key, <c>market:symbol</c>, for example <c>NYSE:KO</c> or <c>CRYPTO:BTC-USD</c>.
/// Both parts are upper case; parsing upper-cases its input (a US symbol in mixed case is refused) and puts the symbol in its market's one spelling
/// (<see cref="VenueSymbols"/>), so two spellings of one symbol are one key. Under a blockchain's code (<see cref="TokenChains"/>) the
/// symbol is a contract address in that chain's canonical spelling, for example <c>SOLANA:So11...112</c>.
/// </summary>
public readonly record struct InstrumentRef
{
    /// <summary>Longest market code.</summary>
    public const int MaxMarketLength = 16;

    /// <summary>Longest symbol, contract addresses aside.</summary>
    public const int MaxSymbolLength = 32;

    private InstrumentRef(string market, string symbol)
    {
        Market = market;
        Symbol = symbol;
    }

    /// <summary>The market code: upper-case letters, digits and underscores.</summary>
    public string Market { get; }

    /// <summary>The symbol in its market's canonical spelling, or a token's canonical contract address.</summary>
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

        // Upper-casing maps a few other letters into ASCII, which would let two spellings name one instrument.
        if (!System.Text.Ascii.IsValid(s))
        {
            return false;
        }

        string market = s[..colon].ToUpperInvariant();
        if (TokenChains.IsChain(market))
        {
            if (!TokenChains.TryCanonicalAddress(market, s[(colon + 1)..], out string? address))
            {
                return false;
            }

            result = new InstrumentRef(market, address);
            return true;
        }

        string symbol = s[(colon + 1)..];
        if (!IsMarketCode(market)
            || symbol.Length > MaxSymbolLength
            || !VenueSymbols.TryCanonical(market, symbol, out string? canonical))
        {
            return false;
        }

        result = new InstrumentRef(market, canonical);
        return true;
    }

    /// <summary>True for a market code as references store it: up to <see cref="MaxMarketLength"/> upper-case letters, digits and underscores.</summary>
    public static bool IsMarketCode(string? market) =>
        market is { Length: > 0 and <= MaxMarketLength }
        && market.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');

    public override string ToString() => $"{Market}:{Symbol}";
}
