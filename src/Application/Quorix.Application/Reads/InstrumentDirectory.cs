// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>
/// Looks instruments up in the market catalog and places them in the web's market groups. Only catalog
/// instruments have pages; an instrument missing from the catalog is below the liquidity floor.
/// </summary>
public sealed class InstrumentDirectory(MarketCatalog catalog)
{
    private static readonly HashSet<string> UsEquityVenues = new(["US", "NYSE", "NASDAQ", "AMEX", "ARCA", "BATS", "CBOE"], StringComparer.Ordinal);

    /// <summary>Catalog instruments, in catalog order.</summary>
    public IReadOnlyList<Instrument> Instruments => catalog.Instruments;

    /// <summary>The catalog instrument, or null.</summary>
    public Instrument? Find(InstrumentRef instrument) => catalog.FindInstrument(instrument);

    /// <summary>The market, or null when the catalog does not list it.</summary>
    public Market? Market(string code) => catalog.Markets.FirstOrDefault(m => m.Code == code);

    /// <summary>The catalog's tags for a context dimension.</summary>
    public IReadOnlyList<string> Tags(Domain.Contexts.ContextDimension dimension) =>
        catalog.Vocabulary.TryGetValue(dimension, out var tags) ? tags : [];

    /// <summary>
    /// Resolves a page identifier: <c>MARKET:SYMBOL</c>, or a bare symbol that exactly one catalog
    /// instrument has. Case-insensitive. Null when nothing, or more than one instrument, matches.
    /// </summary>
    public Instrument? Resolve(string identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        if (identifier.Contains(':', StringComparison.Ordinal))
        {
            return InstrumentRef.TryParse(identifier, out InstrumentRef parsed) ? Find(parsed) : null;
        }

        Instrument[] matches = [.. catalog.Instruments.Where(i => string.Equals(i.Ref.Symbol, identifier, StringComparison.OrdinalIgnoreCase))];
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>The identifier a page is reached by: the bare symbol when it is unique in the catalog, else <c>MARKET:SYMBOL</c>.</summary>
    public string PageSymbol(InstrumentRef instrument) =>
        catalog.Instruments.Count(i => i.Ref.Symbol == instrument.Symbol) <= 1 ? instrument.Symbol : instrument.ToString();

    /// <summary>
    /// The web's market group and short label, or null for an equity venue it has no group for (such an
    /// instrument stays off the map and has no page).
    /// </summary>
    public static (string Code, string Label)? Group(InstrumentRef instrument, AssetClass assetClass) => assetClass switch
    {
        AssetClass.Crypto => ("CRYPTO", "Crypto"),
        AssetClass.Fx => ("FX", "FX"),
        AssetClass.Prediction => ("PREDICTION", "Prediction"),
        AssetClass.Commodity or AssetClass.Rates => ("FUTURES", "Futures"),
        _ when UsEquityVenues.Contains(instrument.Market) => ("US", "US"),
        _ when instrument.Market is "ASX" or "LSE" or "TSX" => (instrument.Market, instrument.Market),
        _ => null,
    };

    /// <summary>The market groups a home-page filter selects; null for <c>all</c>.</summary>
    public static string? FilterGroup(string filter) => filter switch
    {
        "all" => null,
        "us" => "US",
        "asx" => "ASX",
        "crypto" => "CRYPTO",
        "futures" => "FUTURES",
        "fx" => "FX",
        "prediction" => "PREDICTION",
        _ => throw new ArgumentOutOfRangeException(nameof(filter), filter, "Unknown market filter."),
    };

    /// <summary>The home-page filters, as the contract names them.</summary>
    public static IReadOnlyList<string> Filters { get; } = ["all", "us", "asx", "crypto", "futures", "fx", "prediction"];

    /// <summary>The asset-class label shown on an instrument page.</summary>
    public static string AssetClassLabel(AssetClass assetClass) => assetClass switch
    {
        AssetClass.Fx => "FX",
        AssetClass.Rates => "Rates",
        _ => assetClass.ToString(),
    };
}
