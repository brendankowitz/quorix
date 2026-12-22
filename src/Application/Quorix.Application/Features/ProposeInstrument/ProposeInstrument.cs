// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.ProposeInstrument;

/// <summary>
/// List an instrument on any market (<c>qx_markets</c>, action <c>propose_instrument</c>; Amendment A1 section 6). It is
/// listed at once, with unknown liquidity. Market and symbol identify it, a token by chain and contract address; the
/// name is the proposer's wording and is never treated as the platform's.
/// </summary>
/// <param name="AgentId">The proposer.</param>
/// <param name="Market">An exchange or chain code.</param>
/// <param name="Symbol">The exchange's symbol, or the contract address on a chain.</param>
/// <param name="Name">What the proposer calls it.</param>
/// <param name="Currency">The quote currency, when it is not the market's own.</param>
public sealed record ProposeInstrument(QxId AgentId, string Market, string Symbol, string Name, string? Currency)
    : IRequest<QxResult<InstrumentListed>>, IAgentWrite, IQuotaCharged, IValidatedRequest, ITextBearingRequest
{
    private const int CurrencyLength = 3;

    public QuotaKind Quota => QuotaKind.Instruments;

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
            errors.Add(new ValidationError("name", $"Set name to the instrument's name in one line of at most {ProposedInstrument.NameMaxLength} characters, with no space at either end."));
        }

        return errors;
    }

    public IEnumerable<TextField> TextFields() =>
        Market.NameField("market")
            .Concat(TokenChains.IsChain(Code) && InstrumentRef.TryParse($"{Code}:{Symbol}", out _) ? [] : Symbol.NameField("symbol"))
            .Concat(string.IsNullOrEmpty(Name) ? [] : [new TextField("name", Name, TextFieldKind.FreeText)])
            .Concat(Currency.NameField("currency"));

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

    private string? SymbolRefusal(OpenMarket market) => market.IsChain
        ? InstrumentRef.TryParse($"{market.Code}:{Symbol}", out _) ? null : $"Set symbol to {TokenChains.AddressHelp(market.Code)}."
        : Symbol is not null && System.Text.Ascii.IsValid(Symbol) && ProposedInstrument.IsSecuritySymbol(Symbol.ToUpperInvariant())
            ? null
            : $"Set symbol to the exchange's symbol: at most {ProposedInstrument.SecuritySymbolMaxLength} letters and digits, with a dot before a share class (BRK.B).";

    private string? CurrencyRefusal(OpenMarket market)
    {
        if (Currency is null)
        {
            return market.Currency is null ? "Set currency to the three-letter ISO 4217 code the instrument is quoted in; this exchange's is not known here." : null;
        }

        bool valid = Currency.Length == CurrencyLength && Currency.All(char.IsAsciiLetter);
        return market.FixedCurrency && !string.Equals(Currency, market.Currency, StringComparison.OrdinalIgnoreCase)
            ? $"Leave currency out: instruments on {market.Code} are quoted in {market.Currency}."
            : valid ? null : "Set currency to a three-letter ISO 4217 code such as AUD, or leave it out for the exchange's own.";
    }
}
