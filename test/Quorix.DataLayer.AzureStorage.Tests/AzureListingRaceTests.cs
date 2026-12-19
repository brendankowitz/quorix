// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// The instrument listing's visibility protocol at the exact interleavings a random race rarely hits. A projection
/// writes its entry between two reads of the thesis's state row; a visibility decision swaps the state row and the
/// entry in one transaction. Whatever lands between those steps, a hidden thesis ends unlisted, and a restore that
/// wins is never undone.
/// </summary>
public sealed class AzureListingRaceTests(AzuriteFixture fixture)
{
    // The projection's ByInstrument requests: (1) read the state, (2) insert the entry, (3) read the state again,
    // (4) read the entry, then its cleanup transaction.
    private const int ProjectionInsert = 2;
    private const int ProjectionEntryRead = 4;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ByInstrument => fixture.Prefix + TableNames.ByInstrument;

    [Fact]
    public async Task GivenProjectionPausedAfterFindingNoHiddenState_WhenAHideRunsBeforeItListsTheThesis_ThenTheProjectionTakesItsEntryOutAgainAndARestoreListsItOnce()
    {
        // Arrange: hold the insert, so the hide sees no entry and writes only its state row.
        Thesis thesis = NewThesis();
        (TableServiceClient gated, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, ByInstrument, ProjectionInsert);
        AzureThesisStore projecting = new(new StorageTables(gated, fixture.Prefix));
        AzureThesisStore deciding = new(fixture.Tables);

        // Act
        Task publish = projecting.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        ListingVisibilityResult hidden = await deciding.SetInstrumentListingVisibilityAsync(thesis, true, 1, Ct);
        gate.Release();
        await publish;
        int listedWhileHidden = (await deciding.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.Count;
        await deciding.SetInstrumentListingVisibilityAsync(thesis, false, 2, Ct);

        // Assert
        hidden.ShouldBe(ListingVisibilityResult.Applied);
        listedWhileHidden.ShouldBe(0);
        (await deciding.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.ShouldHaveSingleItem().Item.Id.ShouldBe(thesis.Id);
    }

    [Fact]
    public async Task GivenHidePausedBeforeItsTransactionAfterReadingNoEntry_WhenAProjectionListsTheThesisMeanwhile_ThenTheHideTakesTheEntryOut()
    {
        // Arrange: the hide reads the state and the entry (neither exists), then its transaction is held; a
        // projection lists the thesis and checks the state before the hide lands, so only the hide can notice.
        Thesis thesis = NewThesis();
        (TableServiceClient gated, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, NthRequestGate.Batch, 1);
        AzureThesisStore deciding = new(new StorageTables(gated, fixture.Prefix));
        AzureThesisStore projecting = new(fixture.Tables);

        // Act
        Task<ListingVisibilityResult> hide = deciding.SetInstrumentListingVisibilityAsync(thesis, true, 1, Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await projecting.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        gate.Release();
        ListingVisibilityResult result = await hide;

        // Assert
        result.ShouldBe(ListingVisibilityResult.Applied);
        (await projecting.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenProjectionThatSawTheThesisHidden_WhenARestoreLandsBeforeItsCleanup_ThenTheEntryStaysAndNoHideIsRecreated()
    {
        // Arrange: a hide lands while the projection's insert is held, so its second state read finds the thesis
        // hidden; then its entry read is held while an overturn's restore lands.
        Thesis thesis = NewThesis();
        NthRequestGate insert = new(ByInstrument, ProjectionInsert);
        NthRequestGate entryRead = new(ByInstrument, ProjectionEntryRead);
        AzureThesisStore projecting = new(new StorageTables(NthRequestGate.Client(fixture.ConnectionString, insert, entryRead), fixture.Prefix));
        AzureThesisStore deciding = new(fixture.Tables);

        // Act
        Task publish = projecting.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await insert.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await deciding.SetInstrumentListingVisibilityAsync(thesis, true, 1, Ct);
        insert.Release();
        await entryRead.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        ListingVisibilityResult restored = await deciding.SetInstrumentListingVisibilityAsync(thesis, false, 2, Ct);
        entryRead.Release();
        await publish;

        // Assert: the projection's cleanup was conditional on the hidden state it read, so it failed and stopped.
        restored.ShouldBe(ListingVisibilityResult.Applied);
        (await deciding.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.ShouldHaveSingleItem().Item.Id.ShouldBe(thesis.Id);
        (await deciding.SetInstrumentListingVisibilityAsync(thesis, false, 2, Ct)).ShouldBe(ListingVisibilityResult.Unchanged);
    }

    private static Thesis NewThesis() => Samples.Thesis(instrument: InstrumentRef.Create(Samples.NewMarket(), "KO"));
}
