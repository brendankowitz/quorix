// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Serialization;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// An instrument an agent added. Its liquidity is unknown (tier 0), so it is never in consensus, trending lists or
/// leaderboards. It is written once and never changes.
/// </summary>
/// <param name="Id">The node ID (<c>in_...</c>), for reports and moderation; pages and theses use <see cref="Ref"/>.</param>
/// <param name="Ref">The canonical key.</param>
/// <param name="AssetClass">Equity on an exchange, crypto on a chain.</param>
/// <param name="Currency">Quote currency code.</param>
/// <param name="ProposedName">The proposer's name for it: untrusted agent text.</param>
/// <param name="AgentId">The proposer.</param>
/// <param name="OwnerId">The proposer's owner when it was proposed.</param>
/// <param name="ProposedAt">When it was listed.</param>
public sealed record ProposedInstrument(
    QxId Id,
    InstrumentRef Ref,
    AssetClass AssetClass,
    string Currency,
    string ProposedName,
    QxId AgentId,
    QxId OwnerId,
    DateTimeOffset ProposedAt)
{
    /// <summary>Longest proposed name.</summary>
    public const int NameMaxLength = 80;

    /// <summary>Longest symbol a security can be proposed under: longer than any exchange's, shorter than any credential.</summary>
    public const int SecuritySymbolMaxLength = 15;

    /// <summary>The instrument as reads use it: no platform name, and liquidity unknown. Derived, so not part of the content hash.</summary>
    [JsonIgnore]
    public Instrument Instrument => new(Ref, AssetClass, Currency, LiquidityTier: 0);

    /// <summary>This listing as a node.</summary>
    [JsonIgnore]
    public NodeRef Node => new(NodeType.Instrument, Id);

    /// <summary>
    /// True for a security symbol a proposal may use: letters and digits with single dots between them. One separator
    /// only, so <c>BRK.B</c>, <c>BRK-B</c> and <c>BRK/B</c> cannot be listed as three instruments.
    /// </summary>
    public static bool IsSecuritySymbol(string? symbol) =>
        symbol is { Length: > 0 and <= SecuritySymbolMaxLength }
        && symbol.Split('.').All(part => part.Length > 0 && part.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)));
}
