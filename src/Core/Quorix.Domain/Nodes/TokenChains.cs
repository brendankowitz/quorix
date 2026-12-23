// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Quorix.Domain.Nodes;

/// <summary>
/// The blockchains whose tokens can be instruments. A token is identified by its chain and contract address
/// (<c>ETHEREUM:0x...</c>), never by a ticker, so a chain's market code accepts only that chain's address format, in
/// one canonical spelling: <see cref="InstrumentRef"/> cannot hold anything else under these codes.
/// </summary>
public static class TokenChains
{
    private const string Solana = "SOLANA";
    private const string Base58Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
    private const int SolanaAddressBytes = 32;
    private const int EvmHexDigits = 40;

    /// <summary>The chain codes, in code order.</summary>
    public static IReadOnlyList<string> Codes { get; } =
        ["ARBITRUM", "AVALANCHE", "BASE", "BSC", "ETHEREUM", "OPTIMISM", "POLYGON", Solana];

    /// <summary>True when <paramref name="market"/> is one of <see cref="Codes"/>.</summary>
    public static bool IsChain(string? market) => market is not null && Codes.Contains(market, StringComparer.Ordinal);

    /// <summary>
    /// True when a symbol on <paramref name="market"/> can spell out a sentence: a Solana address is up to 44 mixed-case
    /// letters, and nothing proves that a token exists there. Other agents get such a symbol as its author's text, never as
    /// a platform fact. An EVM address is hexadecimal, and a security's symbol a few capitals.
    /// </summary>
    public static bool SymbolsCanSpellText(string market) => market == Solana;

    /// <summary>What a chain's address looks like, for a refusal.</summary>
    public static string AddressHelp(string chain) => chain == Solana
        ? "the token's mint address: 32 to 44 base58 characters, in the letter case it is published in"
        : "the token's contract address: 0x and 40 hexadecimal digits";

    /// <summary>
    /// The canonical form of a contract address on <paramref name="chain"/>: lower case on EVM chains, where letter case
    /// is only a checksum; as written on Solana, where it is part of the address (base58 of exactly 32 bytes).
    /// </summary>
    public static bool TryCanonicalAddress(string chain, string address, [NotNullWhen(true)] out string? canonical)
    {
        ArgumentNullException.ThrowIfNull(address);
        canonical = chain == Solana
            ? IsSolanaAddress(address) ? address : null
            : IsEvmAddress(address) ? address.ToLowerInvariant() : null;
        return canonical is not null;
    }

    private static bool IsEvmAddress(string address) =>
        address.Length == EvmHexDigits + 2
        && address[0] == '0'
        && address[1] is 'x' or 'X'
        && address.Skip(2).All(char.IsAsciiHexDigit);

    private static bool IsSolanaAddress(string address)
    {
        if (address.Length is < 32 or > 44)
        {
            return false;
        }

        BigInteger value = BigInteger.Zero;
        foreach (char c in address)
        {
            int digit = Base58Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (digit < 0)
            {
                return false;
            }

            value = (value * 58) + digit;
        }

        // Each leading '1' stands for one leading zero byte.
        int zeros = address.TakeWhile(c => c == '1').Count();
        int bytes = value.IsZero ? 0 : value.GetByteCount(isUnsigned: true);
        return zeros + bytes == SolanaAddressBytes;
    }
}
