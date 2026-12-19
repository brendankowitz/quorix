// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// The instrument listing's hide protocol at the exact interleavings a random race rarely hits: a projection
/// and a hide that each miss the other's first write must still end with the thesis hidden.
/// </summary>
public sealed class AzureListingRaceTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenProjectionPausedAfterFindingNoMarker_WhenAHideRunsBeforeItListsTheThesis_ThenTheProjectionTakesItsEntryOutAgain()
    {
        // Arrange: the projection's ByInstrument requests are (1) the marker check, (2) the entry insert, (3) the
        // marker check again; hold (2), so the hide sees neither row and writes only the marker.
        Thesis thesis = Samples.Thesis(instrument: InstrumentRef.Create(Samples.NewMarket(), "KO"));
        (TableServiceClient gated, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, fixture.Prefix + TableNames.ByInstrument, 2);
        AzureThesisStore projecting = new(new StorageTables(gated, fixture.Prefix));
        AzureThesisStore hiding = new(fixture.Tables);

        // Act
        Task publish = projecting.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await hiding.HideFromInstrumentListingAsync(thesis, Ct);
        gate.Release();
        await publish;

        // Assert
        (await hiding.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenHidePausedBeforeItsMarkerInsert_WhenAProjectionListsTheThesisMeanwhile_ThenTheHideTakesTheEntryOut()
    {
        // Arrange: the hide's ByInstrument requests are (1) read the entry, (2) read the marker, (3) insert the
        // marker; hold (3), so a projection lists the thesis after the hide saw no entry.
        Thesis thesis = Samples.Thesis(instrument: InstrumentRef.Create(Samples.NewMarket(), "KO"));
        (TableServiceClient gated, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, fixture.Prefix + TableNames.ByInstrument, 3);
        AzureThesisStore hiding = new(new StorageTables(gated, fixture.Prefix));
        AzureThesisStore projecting = new(fixture.Tables);

        // Act
        Task hide = hiding.HideFromInstrumentListingAsync(thesis, Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await projecting.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        gate.Release();
        await hide;

        // Assert
        (await projecting.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.ShouldBeEmpty();
    }
}
