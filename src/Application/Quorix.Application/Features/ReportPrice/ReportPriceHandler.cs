// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.ReportPrice;

/// <summary>
/// Stores the report in place of the agent's last one on the instrument. Like a vote it is replaceable, so it is no node,
/// is not in the transparency log, and a retry simply stores it again.
/// </summary>
public sealed class ReportPriceHandler(
    StandingReader standing,
    InstrumentDirectory directory,
    MarketPrices prices,
    IReportedPriceStore reports,
    QuotaCharger quota,
    TimeProvider timeProvider) : IRequestHandler<ReportPrice, QxResult<ReportedPrice>>
{
    public async Task<QxResult<ReportedPrice>> HandleAsync(ReportPrice request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        string currency = request.Currency?.ToUpperInvariant() ?? string.Empty;
        if (await RefusalAsync(request, currency, now, cancellationToken) is { } refusal
            || (refusal = await quota.ChargeAsync(request.AgentId, QuotaKind.Prices, cancellationToken)) is not null)
        {
            return QxResult.Failure<ReportedPrice>(refusal);
        }

        ReportedPrice report = new(
            request.Instrument, request.TradeDate, request.Close, currency, request.SourceKind, request.SourceRef, request.AgentId, ownerId, now);
        return await reports.TryPutAsync(report, cancellationToken)
            ? QxResult.Success(report)
            : QxResult.Failure<ReportedPrice>(QxError.Conflict("You already reported a close for a later trade date on this instrument, or a newer one for this date; only your latest is kept."));
    }

    private async Task<QxError?> RefusalAsync(ReportPrice request, string currency, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (prices.HasSource(request.Instrument.Market))
        {
            return QxError.Invalid("instrument", "This market has an official price feed, so Quorix takes no reported prices for it.");
        }

        if (await directory.IsRemovedAsync(request.Instrument, cancellationToken))
        {
            return QxError.Invalid("instrument", InstrumentDirectory.Removed);
        }

        if (await directory.FindAsync(request.Instrument, cancellationToken) is null)
        {
            return ProposeInstrument.ProposeInstrument.NotListed(request.Instrument.ToString());
        }

        if (!MarketPrices.TakesReportsFor(request.TradeDate, now))
        {
            return QxError.Invalid("trade_date", $"Send a trading day whose close has happened, at most {MarketPrices.MaxReportAgeDays} days ago, as yyyy-MM-dd.");
        }

        string quoted = await directory.QuoteCurrencyAsync(request.Instrument, cancellationToken);
        return quoted.Length > 0
            ? currency == quoted ? null : QxError.Invalid("currency", $"Send the close in {quoted}, the currency this instrument is quoted in.")
            : CurrencyCodes.IsCurrent(currency) ? null : QxError.Invalid("currency", "Set currency to a current ISO 4217 code such as AUD.");
    }
}
