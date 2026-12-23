// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Reads;

/// <summary>
/// The prices agents reported, as readers may see them. Display only: nothing that stamps an entry, decides or scores a
/// claim, or computes a consensus, the market map or a leaderboard may read this.
/// </summary>
public sealed partial class PublicReportedPrices(
    IReportedPriceStore reports,
    InstrumentDirectory directory,
    MarketPrices prices,
    ReadVisibility visibility,
    TimeProvider timeProvider,
    ILogger<PublicReportedPrices> logger)
{
    /// <summary>The newest reporters looked at. Each can cost a few storage reads, one after another, on an anonymous page.</summary>
    public const int MaxLookedAt = 40;

    /// <summary>
    /// The newest reported trade date's prices, or null when there are none to show: the market has an official source, the
    /// instrument is not listed (or was removed), or no visible agent reported a day of the last
    /// <see cref="MarketPrices.MaxReportAgeDays"/> in the instrument's currency. One report counts per owner, its newest. A
    /// report by a banned agent, or filed under a banned owner, is left out; so is one that cannot be read, which is logged.
    /// </summary>
    public async Task<ShownReportedPrice?> GetAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        if (prices.HasSource(instrument.Market) || await directory.FindAsync(instrument, cancellationToken) is null)
        {
            return null;
        }

        string quoted = await directory.QuoteCurrencyAsync(instrument, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        HashSet<QxId> owners = [];
        List<(PublicAuthor Author, ReportedPrice Report)> shown = [];

        // Newest trade date first, so the first report that may be shown decides the date.
        foreach (StoredReportedPrice stored in await reports.ListNewestAsync(instrument, MaxLookedAt, cancellationToken))
        {
            if (stored.Report is not { } report)
            {
                LogUnreadable(logger, instrument, stored.Agent, stored.Error ?? "unknown");
                continue;
            }

            (DateOnly on, string currency) = shown.Count > 0 ? (shown[0].Report.TradeDate, shown[0].Report.Currency) : (report.TradeDate, quoted.Length > 0 ? quoted : report.Currency);
            if (report.TradeDate == on && report.Currency == currency
                && prices.TakesReportsFor(instrument.Market, on, now)
                && await AuthorAsync(report, cancellationToken) is { } author
                && owners.Add(author.Agent.OwnerId ?? report.OwnerId))
            {
                shown.Add((author, report));
            }
        }

        if (shown.Count == 0)
        {
            return null;
        }

        long[] closes = [.. shown.Select(s => s.Report.Close.Micros).Order()];
        return new ShownReportedPrice(shown[0].Report.TradeDate, Median(closes), shown[0].Report.Currency, Disagree(closes[0], closes[^1]), shown);
    }

    private static Price Median(long[] sorted)
    {
        int middle = sorted.Length / 2;
        return new Price(sorted.Length % 2 == 1 ? sorted[middle] : sorted[middle - 1] + ((sorted[middle] - sorted[middle - 1]) / 2));
    }

    // More than 0.5% of the lowest.
    private static bool Disagree(long lowest, long highest) => (Int128)(highest - lowest) * 1_000 > (Int128)lowest * 5;

    private async Task<PublicAuthor?> AuthorAsync(ReportedPrice report, CancellationToken cancellationToken)
    {
        try
        {
            return await visibility.FilingAuthorAsync(report.AgentId, report.OwnerId, cancellationToken);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, report.Instrument, report.AgentId.ToString(), exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(EventId = 3108, Level = LogLevel.Error, Message = "The price agent {AgentId} reported for {Instrument} cannot be shown ({Error}), so it is left out.")]
    private static partial void LogUnreadable(ILogger logger, InstrumentRef instrument, string agentId, string error);
}
