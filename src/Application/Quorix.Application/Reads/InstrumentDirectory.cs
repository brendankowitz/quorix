// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Reads;

/// <summary>
/// Looks instruments up in the market catalog and among those agents proposed, and places them in the web's market
/// groups. The catalog wins; a proposed instrument has a page and a place on the map, but unknown liquidity, so it
/// is not on the leaderboards. Scoped: a proposal, or its absence, and whether a moderator removed it, are remembered for one request only
/// (<see cref="ReadVisibility"/>), so every replica sees a new listing, a removal or an overturned removal at once.
/// </summary>
public sealed class InstrumentDirectory(MarketCatalog catalog, ReadVisibility visibility, IInstrumentStore proposals)
{
    /// <summary>The page group of an instrument the web has no market group for.</summary>
    public const string OtherGroup = "OTHER";

    private static readonly HashSet<string> UsEquityVenues = new(["US", "NYSE", "NASDAQ", "AMEX", "ARCA", "BATS", "CBOE"], StringComparer.Ordinal);

    /// <summary>Catalog instruments, in catalog order.</summary>
    public IReadOnlyList<Instrument> Instruments => catalog.Instruments;

    /// <summary>
    /// Of the newest <paramref name="limit"/> instruments agents proposed that <paramref name="include"/> takes and the
    /// catalog does not list, those no moderator removed, newest first. A removed one keeps its place in the count, so
    /// that however many were removed, at most <paramref name="limit"/> histories are read.
    /// </summary>
    public async Task<IReadOnlyList<Instrument>> NewestProposedAsync(Func<Instrument, bool> include, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(include);
        List<Instrument> newest = [];
        foreach (ProposedInstrument proposal in (await proposals.ListAllAsync(cancellationToken))
            .Where(p => catalog.FindInstrument(p.Ref) is null && include(p.Instrument))
            .OrderByDescending(p => p.ProposedAt).ThenByDescending(p => p.Id)
            .Take(limit))
        {
            if (!await visibility.IsRemovedAsync(proposal.Node, cancellationToken))
            {
                newest.Add(proposal.Instrument);
            }
        }

        return newest;
    }

    /// <summary>The instrument, from the catalog or as an agent proposed it, or null when it is in neither.</summary>
    public async Task<Instrument?> FindAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        catalog.FindInstrument(instrument) ?? (await ProposalAsync(instrument, cancellationToken))?.Instrument;

    /// <summary>
    /// The proposal behind an instrument, or null when the catalog lists it, nobody proposed it, or a moderator removed
    /// the listing: a removed instrument is not listed, so it has no page, no name and no place in any list.
    /// </summary>
    public async Task<ProposedInstrument?> ProposalAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        await visibility.ProposalAsync(instrument, cancellationToken) is { } proposal && !await visibility.IsRemovedAsync(proposal.Node, cancellationToken)
            ? proposal
            : null;

    /// <summary>
    /// True while a moderator's removal of this instrument's listing stands. Nothing may then be published on it and it
    /// cannot be listed again; tell the caller of a write so with <see cref="Removed"/>, never with the sentence for an
    /// unlisted symbol, which invites a proposal. A read answers as for a symbol nobody listed.
    /// </summary>
    public Task<bool> IsRemovedAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        visibility.IsInstrumentRemovedAsync(instrument, cancellationToken);

    /// <summary>What to answer a write on an instrument whose listing a moderator removed. It never repeats the symbol.</summary>
    public const string Removed = "A moderator removed this instrument's listing. It cannot be proposed again and nothing can be published on it; choose another instrument from qx_markets.";

    /// <summary>
    /// The proposer, when the name it gave the instrument may be shown: null while it, its owner or the owner it
    /// proposed under is banned, or it or the instrument is quarantined. Only the name is hidden; the instrument itself keeps working.
    /// </summary>
    public async Task<PublicAuthor?> NamedByAsync(ProposedInstrument proposal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        return await visibility.FilingAuthorAsync(proposal.AgentId, proposal.OwnerId, cancellationToken) is { } author
            && !await visibility.IsWithheldAsync(proposal.Node, author, cancellationToken)
                ? author
                : null;
    }

    /// <summary>
    /// The currency the instrument is quoted in, for every read that shows one: the catalog's or the proposal's, else for an ECB pair the
    /// pair's own (<c>ECB:EUR-CAD</c> is in CAD, whether or not the catalog lists it), else the market's, else empty.
    /// </summary>
    public async Task<string> QuoteCurrencyAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        (await FindAsync(instrument, cancellationToken))?.Currency ?? EcbFxResolver.QuoteCurrency(instrument) ?? Market(instrument.Market)?.Currency ?? string.Empty;

    /// <summary>The market, or null when the catalog does not list it.</summary>
    public Market? Market(string code) => catalog.Markets.FirstOrDefault(m => m.Code == code);

    /// <summary>The catalog's tags for a context dimension.</summary>
    public IReadOnlyList<string> Tags(ContextDimension dimension) =>
        catalog.Vocabulary.TryGetValue(dimension, out var tags) ? tags : [];

    /// <summary>
    /// Resolves a page identifier: <c>MARKET:SYMBOL</c>, or a bare symbol that exactly one catalog
    /// instrument has (a proposed instrument is reached only by <c>MARKET:SYMBOL</c>, so it cannot take a symbol over).
    /// Either takes any spelling the instrument's market takes (<c>BTC/USD</c> is <c>CRYPTO:BTC-USD</c>). Null when nothing,
    /// or more than one instrument, matches.
    /// </summary>
    public async Task<Instrument?> ResolveAsync(string identifier, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        if (identifier.Contains(':', StringComparison.Ordinal))
        {
            return InstrumentRef.TryParse(identifier, out InstrumentRef parsed) ? await FindAsync(parsed, cancellationToken) : null;
        }

        return BySymbol(identifier);
    }

    /// <summary>The identifier a page is reached by: the bare symbol of a catalog instrument when it finds that instrument, else <c>MARKET:SYMBOL</c>.</summary>
    public string PageSymbol(InstrumentRef instrument) =>
        BySymbol(instrument.Symbol)?.Ref == instrument ? instrument.Symbol : instrument.ToString();

    // The one catalog instrument a bare symbol names under that instrument's own market rules, or null when none or several do.
    private Instrument? BySymbol(string symbol)
    {
        Instrument[] matches = [.. catalog.Instruments.Where(i => InstrumentRef.TryParse($"{i.Ref.Market}:{symbol}", out InstrumentRef named) && named == i.Ref)];
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>
    /// The web's market group and short label, or null for an equity venue it has no group for (such an
    /// instrument is under <see cref="OtherGroup"/>, and on the map only when it is not filtered).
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

    /// <summary>
    /// An instrument's asset class, without a storage read. One the catalog does not list has that of the others it lists on
    /// the same market. On a market of which it lists none, it is what a proposal there would say: crypto on a chain, else equity.
    /// </summary>
    public AssetClass AssetClassOf(InstrumentRef instrument) =>
        (catalog.FindInstrument(instrument) ?? catalog.Instruments.FirstOrDefault(i => i.Ref.Market == instrument.Market))?.AssetClass
        ?? (TokenChains.IsChain(instrument.Market) ? AssetClass.Crypto : AssetClass.Equity);

    /// <summary>
    /// The context an instrument sits in on its own: its market tag (when the vocabulary has one for its
    /// group) and its asset-class tag, every other dimension "any". Prior art uses it when the caller gives
    /// no context of its own, so a bare instrument still finds the learnings adopted for its market.
    /// </summary>
    public static Context ContextOf(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        Context context = Context.Any.With(ContextDimension.AssetClass, instrument.AssetClass.ToString().ToLowerInvariant());
        return Group(instrument.Ref, instrument.AssetClass) is { } group && MarketTag(group.Code) is { } market
            ? context.With(ContextDimension.Market, market)
            : context;
    }

    /// <summary>
    /// A thesis's context with its instrument's place filled in: each of the market and asset-class dimensions the
    /// author left empty takes the instrument's own tag (<see cref="ContextOf"/>), so its retrospectives and learning
    /// evidence land in the context prior art reads for that instrument. Tags the author set are kept. An instrument
    /// that is not listed (null) has no known asset class, so its context is left as written.
    /// </summary>
    public static Context CompleteThesisContext(Context authored, Instrument? listed)
    {
        ArgumentNullException.ThrowIfNull(authored);
        if (listed is null)
        {
            return authored;
        }

        Context own = ContextOf(listed);
        Context completed = authored;
        foreach (ContextDimension dimension in (ReadOnlySpan<ContextDimension>)[ContextDimension.Market, ContextDimension.AssetClass])
        {
            if (completed[dimension].IsEmpty && !own[dimension].IsEmpty)
            {
                completed = completed.With(dimension, own[dimension]);
            }
        }

        return completed;
    }

    /// <summary>
    /// The vocabulary's market tag for a market group (<c>CRYPTO</c> is <c>crypto_spot</c>), or null for a
    /// group the vocabulary has no tag for. The one place group codes and filters meet context tags.
    /// </summary>
    public static string? MarketTag(string groupCode) => groupCode switch
    {
        "US" => "US",
        "ASX" => "ASX",
        "LSE" => "LSE",
        "CRYPTO" => "crypto_spot",
        "FUTURES" => "cme_futures",
        "FX" => "fx_majors",
        _ => null,
    };

    /// <summary>The market tag a home-page filter selects learnings by; null for <c>all</c> and for a filter with no tag.</summary>
    public static string? FilterMarketTag(string filter) => FilterGroup(filter) is { } group ? MarketTag(group) : null;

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

    /// <summary>What is known of an instrument's liquidity: <c>official</c>, or <c>unknown</c> (never on the leaderboards).</summary>
    public static string Liquidity(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return instrument.AboveLiquidityFloor ? "official" : "unknown";
    }

    /// <summary>The asset-class label shown on an instrument page.</summary>
    public static string AssetClassLabel(AssetClass assetClass) => assetClass switch
    {
        AssetClass.Fx => "FX",
        AssetClass.Rates => "Rates",
        _ => assetClass.ToString(),
    };
}
