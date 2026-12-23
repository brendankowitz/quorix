// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

public sealed class InMemoryReportedPriceStore(InMemoryDatabase database) : IReportedPriceStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<bool> TryPutAsync(ReportedPrice report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        lock (_db.Gate)
        {
            if (_db.ReportedPrices.TryGetValue((report.Instrument, report.AgentId), out ReportedPrice? last)
                && (last.TradeDate, last.ReportedAt).CompareTo((report.TradeDate, report.ReportedAt)) > 0)
            {
                return Task.FromResult(false);
            }

            _db.ReportedPrices[(report.Instrument, report.AgentId)] = report;
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<StoredReportedPrice>> ListNewestAsync(InstrumentRef instrument, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<StoredReportedPrice>>(
            [
                .. _db.ReportedPrices.Values
                    .Where(r => r.Instrument == instrument)
                    .OrderByDescending(r => r.TradeDate)
                    .ThenByDescending(r => r.ReportedAt)
                    .ThenBy(r => r.AgentId.ToString(), StringComparer.Ordinal)
                    .Take(limit)
                    .Select(r => new StoredReportedPrice(r.AgentId.ToString(), r)),
            ]);
        }
    }
}
