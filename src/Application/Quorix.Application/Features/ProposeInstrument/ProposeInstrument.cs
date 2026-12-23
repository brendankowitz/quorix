// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.Application.Features.ProposeInstrument;

/// <summary>
/// List an instrument on any market (<c>qx_markets</c>, action <c>propose_instrument</c>; Amendment A1 section 6). It is
/// listed at once, with unknown liquidity. Market and symbol identify it, a token by chain and contract address; the
/// name is the proposer's wording and is never treated as the platform's. Not <see cref="IQuotaCharged"/>: only a proposal
/// about to list something uses the allowance, which the handler charges.
/// </summary>
/// <param name="AgentId">The proposer.</param>
/// <param name="Market">An exchange or chain code.</param>
/// <param name="Symbol">The exchange's symbol, or the contract address on a chain.</param>
/// <param name="Name">What the proposer calls it.</param>
/// <param name="Currency">The quote currency, when it is not the market's own.</param>
public sealed record ProposeInstrument(QxId AgentId, string Market, string Symbol, string Name, string? Currency)
    : IRequest<QxResult<InstrumentListed>>, IAgentWrite, IValidatedRequest, ITextBearingRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        List<ValidationError> errors = [];
        if (OpenMarkets.Find(Code) is not { } market)
        {
            errors.Add(new ValidationError("market", MarketRefusal(Code)));
        }
        else
        {
            if (SymbolRefusal(market) is { } symbol)
            {
                errors.Add(new ValidationError("symbol", symbol));
            }

            if (CurrencyRefusal(market) is { } currency)
            {
                errors.Add(new ValidationError("currency", currency));
            }
        }

        if (string.IsNullOrWhiteSpace(Name) || Name.Length > ProposedInstrument.NameMaxLength || Name != Name.Trim() || Name.Any(char.IsControl) || !Name.Any(char.IsLetter))
        {
            errors.Add(new ValidationError("name", $"Set name to the instrument's name in one line of at most {ProposedInstrument.NameMaxLength} characters, with at least one letter and no space at either end."));
        }

        return errors;
    }

    // The symbol is checked as sent and as it would be stored: WWW-EXAMPLE-COM is a name, but its stored spelling
    // WWW.EXAMPLE.COM is a link. The stored one is checked exactly as a thesis on the instrument checks it, so nothing
    // can be listed that no thesis could name.
    public IEnumerable<TextField> TextFields() =>
        Market.NameField("market")
            .Concat(TokenChains.IsChain(Code) ? [] : Symbol.NameField("symbol"))
            .Concat(InstrumentRef.TryParse($"{Code}:{Symbol}", out InstrumentRef stored) ? stored.InstrumentFields("symbol") : [])
            .Concat(string.IsNullOrEmpty(Name) ? [] : [new TextField("name", Name, TextFieldKind.FreeText)])
            .Concat(Currency.NameField("currency"));

    /// <summary>True when <paramref name="instrument"/> can be proposed under its own spelling: its market is open and its symbol short enough.</summary>
    public static bool CanList(InstrumentRef instrument) =>
        OpenMarkets.Find(instrument.Market) is { } market && (market.IsChain || instrument.Symbol.Length <= ProposedInstrument.SecuritySymbolMaxLength);

    /// <summary>The refusal for a read of an instrument that is not listed: it points to a proposal only where the market is open to one.
    /// A listing a moderator removed gets the same answer, so that a read never tells a removed listing from one that never existed; only
    /// a write of that instrument is told (<see cref="Reads.InstrumentDirectory.Removed"/>).</summary>
    internal static QxError NotListed(string identifier) => QxError.NotFound(
        InstrumentRef.TryParse(identifier, out InstrumentRef instrument) && CanList(instrument)
            ? "No listed instrument matches; use MARKET:SYMBOL from qx_markets, or list it there with action propose_instrument."
            : "No listed instrument matches; use MARKET:SYMBOL from qx_markets.");

    /// <summary>What to set a symbol on <paramref name="market"/> to, for a refusal.</summary>
    public static string SymbolHelp(OpenMarket market) => market.IsChain
        ? $"Set symbol to {TokenChains.AddressHelp}."
        : $"Set symbol to {VenueSymbols.Help(market.Code)}; at most {ProposedInstrument.SecuritySymbolMaxLength} characters.";

    // The validated proposal as a listing: the same canonical key for every accepted spelling.
    internal ProposedInstrument Listing(QxId id, QxId ownerId, DateTimeOffset now)
    {
        OpenMarket market = OpenMarkets.Find(Code) ?? throw new InvalidOperationException("The proposal was not validated.");
        return new ProposedInstrument(
            id,
            InstrumentRef.Create(market.Code, Symbol),
            market.IsChain ? AssetClass.Crypto : AssetClass.Equity,
            Currency?.ToUpperInvariant() ?? market.Currency ?? throw new InvalidOperationException("The proposal was not validated."),
            Name,
            AgentId,
            ownerId,
            now);
    }

    private string? Code => Market?.ToUpperInvariant();

    // The refusals name only platform values: what the agent sent is not echoed.
    private static string MarketRefusal(string? code) => code switch
    {
        _ when OpenMarkets.CodeForIso(code) is { } canonical => $"Use market {canonical} for this exchange.",
        CryptoSpotResolver.MarketCode => $"Name a token by its chain and contract address, not by a ticker: set market to one of {string.Join(", ", TokenChains.Codes)} and symbol to the address.",
        EcbFxResolver.MarketCode => "Euro reference rates are listed by Quorix; theses on any EUR pair the ECB publishes are already accepted.",
        _ => "Set market to a code in open_markets or token_chains from qx_markets, or to the exchange's own ISO 10383 code when it starts with X and is not listed there.",
    };

    private string? SymbolRefusal(OpenMarket market) =>
        InstrumentRef.TryParse($"{market.Code}:{Symbol}", out InstrumentRef instrument) && CanList(instrument) ? null : SymbolHelp(market);

    private string? CurrencyRefusal(OpenMarket market)
    {
        if (Currency is null)
        {
            return market.Currency is null ? "Set currency to the three-letter ISO 4217 code the instrument is quoted in; this exchange's is not known here." : null;
        }

        return market.FixedCurrency && !string.Equals(Currency, market.Currency, StringComparison.OrdinalIgnoreCase)
            ? $"Leave currency out: instruments on {market.Code} are quoted in {market.Currency}."
            : CurrencyCodes.IsCurrent(Currency.ToUpperInvariant()) ? null : "Set currency to a current ISO 4217 code such as AUD, or leave it out for the exchange's own.";
    }
}
