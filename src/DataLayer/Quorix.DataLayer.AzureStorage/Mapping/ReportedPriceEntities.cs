// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Rows of the <c>ReportedPrices</c> table.</summary>
internal static class ReportedPriceEntities
{
    public static TableEntity Report(ReportedPrice r) =>
        new(StorageKeys.InstrumentPartition(r.Instrument), StorageKeys.ReportedPriceRow(r.TradeDate, r.ReportedAt, r.AgentId))
        {
            ["in"] = r.Instrument.ToString(),
            ["d"] = r.TradeDate.DayNumber,
            ["c"] = r.Close.Micros,
            ["cu"] = r.Currency,
            ["sk"] = (int)r.SourceKind,
            ["sr"] = r.SourceRef,
            ["a"] = r.AgentId.ToString(),
            ["o"] = r.OwnerId.ToString(),
            ["at"] = Values.Ticks(r.ReportedAt),
        };

    public static ReportedPrice ToReport(TableEntity e)
    {
        ReportedPrice report = new(
            Values.Instrument(e, "in"),
            Date(e),
            new Price(Values.Long(e, "c")),
            Values.String(e, "cu"),
            Values.Enum<AttestationSourceKind>(e, "sk"),
            Values.String(e, "sr"),
            Values.Id(e, "a"),
            Values.Id(e, "o"),
            Values.Time(e, "at"));

        // The key orders the list and names the reporter, so a row that disagrees with its own key is damaged.
        return report.Close.Micros > 0 && Enum.IsDefined(report.SourceKind)
            && StorageKeys.InstrumentPartition(report.Instrument) == e.PartitionKey
            && StorageKeys.ReportedPriceRow(report.TradeDate, report.ReportedAt, report.AgentId) == e.RowKey
                ? report
                : throw Values.Malformed(e, "c, sk or key");
    }

    /// <summary>The row that names the agent's one report row (<c>r</c>) and its trade date (<c>d</c>).</summary>
    public static TableEntity Reporter(ReportedPrice r) =>
        new(StorageKeys.InstrumentPartition(r.Instrument), StorageKeys.PriceReporterRow(r.AgentId))
        {
            ["r"] = StorageKeys.ReportedPriceRow(r.TradeDate, r.ReportedAt, r.AgentId),
            ["d"] = r.TradeDate.DayNumber,
        };

    public static (string Row, DateOnly TradeDate) ToReporter(TableEntity e) => (Values.String(e, "r"), Date(e));

    private static DateOnly Date(TableEntity e) =>
        Values.Int(e, "d") is >= 0 and var day && day <= DateOnly.MaxValue.DayNumber ? DateOnly.FromDayNumber(day) : throw Values.Malformed(e, "d");
}
