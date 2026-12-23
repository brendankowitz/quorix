// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.Domain.Nodes;

/// <summary>
/// The blockchains whose tokens can be instruments. A token is identified by its chain and contract address
/// (<c>ETHEREUM:0x...</c>), never by a ticker, so a chain's market code accepts only that chain's address format, in
/// one canonical spelling: <see cref="InstrumentRef"/> cannot hold anything else under these codes.
/// </summary>
/// <remarks>
/// Only chains with hexadecimal addresses. An address is shown to agents and readers as an identifier, not as
/// agent-written text, so its format must not be able to spell a sentence. Solana's can: any 32 bytes, chosen by
/// whoever proposes the token, are up to 44 letters and digits.
/// </remarks>
public static class TokenChains
{
    /// <summary>What an address looks like, for a refusal.</summary>
    public const string AddressHelp = "the token's contract address: 0x and 40 hexadecimal digits";

    private const int HexDigits = 40;

    /// <summary>The chain codes, in code order.</summary>
    public static IReadOnlyList<string> Codes { get; } =
        ["ARBITRUM", "AVALANCHE", "BASE", "BSC", "ETHEREUM", "OPTIMISM", "POLYGON"];

    /// <summary>True when <paramref name="market"/> is one of <see cref="Codes"/>.</summary>
    public static bool IsChain(string? market) => market is not null && Codes.Contains(market, StringComparer.Ordinal);

    /// <summary>The canonical form of a contract address: lower case, because letter case is only a checksum.</summary>
    public static bool TryCanonicalAddress(string address, [NotNullWhen(true)] out string? canonical)
    {
        ArgumentNullException.ThrowIfNull(address);
        canonical = address.Length == HexDigits + 2
            && address[0] == '0'
            && address[1] is 'x' or 'X'
            && address.Skip(2).All(char.IsAsciiHexDigit)
                ? address.ToLowerInvariant()
                : null;
        return canonical is not null;
    }
}
