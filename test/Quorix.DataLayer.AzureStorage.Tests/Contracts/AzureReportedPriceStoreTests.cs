// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing.Contracts;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests.Contracts;

public sealed class AzureReportedPriceStoreTests(AzuriteFixture fixture) : ReportedPriceStoreContract(fixture)
{
    private TableClient Table => fixture.Tables.ReportedPrices;

    [Theory]
    [InlineData("c", null)]
    [InlineData("c", -1L)]
    [InlineData("c", "text")]
    [InlineData("d", -1)]
    [InlineData("d", int.MaxValue)]
    [InlineData("d", 5)]
    [InlineData("sk", 99)]
    [InlineData("a", "nobody")]
    [InlineData("in", "nothing")]
    [InlineData("at", long.MaxValue)]
    public async Task GivenADamagedRow_WhenListed_ThenItIsNamedWithoutAReportAndTheOthersAreRead(string column, object? value)
    {
        // Arrange
        ReportedPrice good = Report(NewInstrument());
        ReportedPrice bad = Report(good.Instrument);
        await Storage.ReportedPrices.TryPutAsync(good, Ct);
        await Storage.ReportedPrices.TryPutAsync(bad, Ct);
        await SpoilAsync(bad, StorageKeys.ReportedPriceRow(bad.TradeDate, bad.ReportedAt, bad.AgentId), column, value);

        // Act
        IReadOnlyList<StoredReportedPrice> listed = await Storage.ReportedPrices.ListNewestAsync(good.Instrument, 10, Ct);

        // Assert
        listed.Count.ShouldBe(2);
        listed.ShouldContain(new StoredReportedPrice(good.AgentId.ToString(), good));
        listed.ShouldContain(new StoredReportedPrice(bad.AgentId.ToString(), null, nameof(InvalidDataException)));
    }

    [Fact]
    public async Task GivenADamagedRow_WhenItsAgentReportsAgain_ThenTheNewReportReplacesIt()
    {
        // Arrange
        ReportedPrice bad = Report(NewInstrument());
        await Storage.ReportedPrices.TryPutAsync(bad, Ct);
        await SpoilAsync(bad, StorageKeys.ReportedPriceRow(bad.TradeDate, bad.ReportedAt, bad.AgentId), "c", null);
        ReportedPrice next = bad with { ReportedAt = bad.ReportedAt.AddHours(1) };

        // Act
        bool stored = await Storage.ReportedPrices.TryPutAsync(next, Ct);

        // Assert
        stored.ShouldBeTrue();
        (await Storage.ReportedPrices.ListNewestAsync(bad.Instrument, 10, Ct)).ShouldBe([new StoredReportedPrice(next.AgentId.ToString(), next)]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("rp:1")]
    [InlineData("rp:1:{agent}")] // Well formed, but names no row.
    public async Task GivenADamagedReporterRow_WhenItsAgentReportsAgain_ThenOnlyTheLatestReportIsKept(string? value)
    {
        // Arrange
        ReportedPrice first = Report(NewInstrument());
        ReportedPrice other = Report(first.Instrument);
        await Storage.ReportedPrices.TryPutAsync(first, Ct);
        await Storage.ReportedPrices.TryPutAsync(other, Ct);
        await SpoilAsync(first, StorageKeys.PriceReporterRow(first.AgentId), "r", value?.Replace("{agent}", first.AgentId.ToString(), StringComparison.Ordinal));
        ReportedPrice next = first with { TradeDate = first.TradeDate.AddDays(1), ReportedAt = first.ReportedAt.AddDays(1) };

        // Act
        bool older = await Storage.ReportedPrices.TryPutAsync(first with { TradeDate = first.TradeDate.AddDays(-1) }, Ct);
        bool stored = await Storage.ReportedPrices.TryPutAsync(next, Ct);

        // Assert
        (older, stored).ShouldBe((false, true));
        (await Storage.ReportedPrices.ListNewestAsync(first.Instrument, 10, Ct)).ShouldBe(
            [new StoredReportedPrice(next.AgentId.ToString(), next), new StoredReportedPrice(other.AgentId.ToString(), other)]);
    }

    private async Task SpoilAsync(ReportedPrice report, string row, string column, object? value)
    {
        TableEntity entity = (await Table.GetEntityAsync<TableEntity>(StorageKeys.InstrumentPartition(report.Instrument), row, cancellationToken: Ct)).Value;
        entity.Remove(column);
        if (value is not null)
        {
            entity[column] = value;
        }

        await Table.UpsertEntityAsync(entity, TableUpdateMode.Replace, Ct);
    }
}
