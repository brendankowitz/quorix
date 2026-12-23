// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>
/// Prices agents reported: only the latest report of each agent on each instrument. Amendment A1 forbids keeping a price
/// series, so a new report replaces the agent's last one and nothing reads an earlier one.
/// </summary>
public interface IReportedPriceStore
{
    /// <summary>
    /// Stores <paramref name="report"/> in place of the agent's last one on the instrument. False, with nothing changed,
    /// when that one is for a later trade date, or for the same date and reported later. A stored report that cannot be read is replaced.
    /// </summary>
    Task<bool> TryPutAsync(ReportedPrice report, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> agents' reports on the instrument: the latest trade date first, and within a date the
    /// latest report first. A row that cannot be read is listed without its report.
    /// </summary>
    Task<IReadOnlyList<StoredReportedPrice>> ListNewestAsync(InstrumentRef instrument, int limit, CancellationToken cancellationToken);
}
