// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IReportedPriceStore"/> contract. Tests share a store, so each uses an instrument of its own.</summary>
public abstract class ReportedPriceStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateOnly Day = new(2026, 5, 29);

    [Fact]
    public async Task GivenAReport_WhenStored_ThenEveryFieldReadsBackAndOtherInstrumentsHaveNone()
    {
        // Arrange: a symbol with a character that keys do not allow.
        string market = Samples.NewMarket();
        ReportedPrice report = Report(InstrumentRef.Create(market, "BRK/B"));

        // Act
        bool stored = await Storage.ReportedPrices.TryPutAsync(report, Ct);

        // Assert
        stored.ShouldBeTrue();
        (await ListAsync(report.Instrument)).ShouldBe([report]);
        (await ListAsync(InstrumentRef.Create(market, "BRK"))).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task GivenAStoredReport_WhenTheAgentReportsTheSameOrALaterDate_ThenOnlyTheNewReportIsKept(int days)
    {
        // Arrange
        ReportedPrice first = Report(NewInstrument());
        ReportedPrice second = first with { TradeDate = Day.AddDays(days), Close = new Price(46_000_000), ReportedAt = first.ReportedAt.AddHours(1) };
        await Storage.ReportedPrices.TryPutAsync(first, Ct);

        // Act
        bool stored = await Storage.ReportedPrices.TryPutAsync(second, Ct);
        bool repeated = await Storage.ReportedPrices.TryPutAsync(second, Ct);

        // Assert
        (stored, repeated).ShouldBe((true, true));
        (await ListAsync(first.Instrument)).ShouldBe([second]);
    }

    [Theory]
    [InlineData(-1, 60)]
    [InlineData(0, -1)] // An older request for the same date that finishes last.
    public async Task GivenAStoredReport_WhenAnOlderOneArrives_ThenItIsRefusedAndNothingChanges(int days, int minutes)
    {
        // Arrange
        ReportedPrice stored = Report(NewInstrument());
        await Storage.ReportedPrices.TryPutAsync(stored, Ct);

        // Act
        bool put = await Storage.ReportedPrices.TryPutAsync(stored with { TradeDate = Day.AddDays(days), Close = new Price(1_000_000), ReportedAt = stored.ReportedAt.AddMinutes(minutes) }, Ct);

        // Assert
        put.ShouldBeFalse();
        (await ListAsync(stored.Instrument)).ShouldBe([stored]);
    }

    [Fact]
    public async Task GivenManyReporters_WhenListed_ThenTheLatestDateThenTheLatestReportComesFirstUpToTheLimit()
    {
        // Arrange
        InstrumentRef instrument = NewInstrument();
        ReportedPrice olderDayReportedLast = Report(instrument) with { TradeDate = Day.AddDays(-1), ReportedAt = Samples.Now.AddHours(9) };
        ReportedPrice early = Report(instrument) with { ReportedAt = Samples.Now.AddHours(1) };
        ReportedPrice late = Report(instrument) with { ReportedAt = Samples.Now.AddHours(2) };
        foreach (ReportedPrice report in (ReportedPrice[])[early, olderDayReportedLast, late])
        {
            await Storage.ReportedPrices.TryPutAsync(report, Ct);
        }

        // Act / Assert
        (await ListAsync(instrument)).ShouldBe([late, early, olderDayReportedLast]);
        (await ListAsync(instrument, 2)).ShouldBe([late, early]);
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => ListAsync(instrument, 0));
    }

    [Fact]
    public async Task GivenOneAgentReportingManyDatesAtOnce_WhenAllAreDone_ThenOnlyTheLatestDateIsKept()
    {
        // Arrange
        ReportedPrice first = Report(NewInstrument());
        ReportedPrice[] rivals = [.. Enumerable.Range(0, 6).Select(i => first with { TradeDate = Day.AddDays(i), ReportedAt = first.ReportedAt.AddMinutes(i) })];

        // Act
        await Task.WhenAll(rivals.Select(r => Task.Run(() => Storage.ReportedPrices.TryPutAsync(r, Ct), Ct)));

        // Assert
        (await ListAsync(first.Instrument)).ShouldBe([rivals[^1]]);
    }

    protected static InstrumentRef NewInstrument() => InstrumentRef.Create(Samples.NewMarket(), "BHP");

    protected static ReportedPrice Report(InstrumentRef instrument) => new(
        instrument, Day, new Price(45_100_000), "AUD", AttestationSourceKind.ExchangeClose, "ASX closing price", Samples.NewId(), Samples.NewId(), Samples.Now);

    private async Task<IReadOnlyList<ReportedPrice>> ListAsync(InstrumentRef instrument, int limit = 10) =>
        [.. (await Storage.ReportedPrices.ListNewestAsync(instrument, limit, Ct)).Select(s => s.Report.ShouldNotBeNull())];
}
