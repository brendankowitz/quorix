// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The ban-driven instrument listing (<see cref="IThesisStore.SetInstrumentListingVisibilityAsync"/>): a hidden
/// thesis leaves the instrument listing and stays out through replays and late projections; a restore puts it back
/// where it was; a decision older than the one applied is refused.
/// </summary>
public abstract class InstrumentListingContract(IStorageFactory factory) : StorageContract(factory)
{
    private IThesisStore Store => Storage.Theses;

    [Fact]
    public async Task GivenListedThesis_WhenHidden_ThenTheInstrumentListingOmitsItAndTheAgentListingKeepsIt()
    {
        // Arrange
        InstrumentRef instrument = NewInstrument();
        Thesis hidden = Samples.Thesis(instrument: instrument);
        Thesis kept = Samples.Thesis(instrument: instrument);
        await Store.PublishAsync(hidden, Samples.Hash("a"), Ct);
        await Store.PublishAsync(kept, Samples.Hash("b"), Ct);

        // Act
        ListingVisibilityResult first = await Hide(hidden, 1);
        ListingVisibilityResult again = await Hide(hidden, 1);

        // Assert
        first.ShouldBe(ListingVisibilityResult.Applied);
        again.ShouldBe(ListingVisibilityResult.Unchanged);
        (await ListedAsync(instrument)).ShouldBe([kept.Id]);
        (await Store.ListByAgentAsync(hidden.AgentId, 10, null, Ct)).Items.Select(l => l.Item.Id).ShouldBe([hidden.Id]);
        (await Store.GetAsync(hidden.Id, null, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenHiddenThesis_WhenItsPublishIsReplayed_ThenItStaysHidden()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        ContentHash hash = Samples.Hash("v1");
        await Store.PublishAsync(thesis, hash, Ct);
        await Hide(thesis, 1);

        // Act
        WriteOutcome outcome = await Store.PublishAsync(thesis, hash, Ct);

        // Assert
        outcome.ShouldBe(WriteOutcome.AlreadyExists);
        (await ListedAsync(thesis.Instrument)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenThesisHiddenBeforeItIsPublished_WhenPublished_ThenItNeverEntersTheInstrumentListing()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Hide(thesis, 1);

        // Act
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);

        // Assert
        (await ListedAsync(thesis.Instrument)).ShouldBeEmpty();
        (await Store.ListByAgentAsync(thesis.AgentId, 10, null, Ct)).Items.Select(l => l.Item.Id).ShouldBe([thesis.Id]);
    }

    [Fact]
    public async Task GivenHiddenThesis_WhenRestored_ThenItReturnsToItsPlaceWithItsFirstListingTimeAndRestoringTwiceChangesNothing()
    {
        // Arrange: three theses on one instrument; the middle one is hidden, then restored after the others moved on.
        InstrumentRef instrument = NewInstrument();
        Thesis older = Samples.Thesis(instrument: instrument);
        Thesis middle = Samples.Thesis(instrument: instrument);
        Thesis newer = Samples.Thesis(instrument: instrument);
        foreach (Thesis thesis in new[] { older, middle, newer })
        {
            await Store.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
        }

        List<Listed<Thesis>> before = await ListedEntriesAsync(instrument);
        await Hide(middle, 1);
        await Task.Delay(TimeSpan.FromMilliseconds(50), Ct); // Listing times come from the store's clock.

        // Act
        ListingVisibilityResult restored = await Restore(middle, 2);
        List<Listed<Thesis>> after = await ListedEntriesAsync(instrument);
        ListingVisibilityResult again = await Restore(middle, 2);

        // Assert: the restore is not a new listing; the entry is where it was, with the time it was first listed.
        restored.ShouldBe(ListingVisibilityResult.Applied);
        again.ShouldBe(ListingVisibilityResult.Unchanged);
        after.Select(l => l.Item.Id).ShouldBe(before.Select(l => l.Item.Id));
        after.Select(l => l.ListedAt).ShouldBe(before.Select(l => l.ListedAt));
        (await ListedEntriesAsync(instrument)).Select(l => l.ListedAt).ShouldBe(before.Select(l => l.ListedAt));
    }

    [Fact]
    public async Task GivenThesisHiddenTwiceAndRestored_WhenItsPublishIsReplayed_ThenItKeepsItsFirstListingTime()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        DateTimeOffset listed = (await ListedEntriesAsync(thesis.Instrument)).Single().ListedAt;
        await Hide(thesis, 1);
        await Restore(thesis, 2);
        await Hide(thesis, 3);
        await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);

        // Act
        await Restore(thesis, 4);
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);

        // Assert
        (await ListedEntriesAsync(thesis.Instrument)).Single().ListedAt.ShouldBe(listed);
    }

    [Fact]
    public async Task GivenThesisNeverHidden_WhenAVisibleDecisionArrivesTwice_ThenTheFirstRecordsItsGenerationWithoutMovingTheEntryAndTheSecondChangesNothing()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        DateTimeOffset listed = (await ListedEntriesAsync(thesis.Instrument)).Single().ListedAt;

        // Act
        ListingVisibilityResult first = await Restore(thesis, 1);
        ListingVisibilityResult again = await Restore(thesis, 1);

        // Assert
        (first, again).ShouldBe((ListingVisibilityResult.Applied, ListingVisibilityResult.Unchanged));
        (await ListedEntriesAsync(thesis.Instrument)).Single().ListedAt.ShouldBe(listed);
    }

    [Fact]
    public async Task GivenAnInitiallyVisibleThesisWhoseOverturnDecisionLandedAtGenerationTwo_WhenADelayedHideOfGenerationOneArrives_ThenItIsRefusedAndTheThesisStaysListed()
    {
        // Arrange: the ban's walk was slow; the overturn's walk recorded "visible" at generation 2 on a thesis
        // that had never been hidden.
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Restore(thesis, 2);

        // Act
        ListingVisibilityResult late = await Hide(thesis, 1);

        // Assert
        late.ShouldBe(ListingVisibilityResult.Stale);
        (await ListedAsync(thesis.Instrument)).ShouldBe([thesis.Id]);
    }

    [Fact]
    public async Task GivenARestoreAtALaterGeneration_WhenAnOlderHideArrives_ThenItIsRefusedAndTheThesisStaysListed()
    {
        // Arrange: a ban's walk computed "hidden" at generation 1, but the overturn's walk (generation 2) ran first.
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Hide(thesis, 1);
        await Restore(thesis, 2);

        // Act
        ListingVisibilityResult stale = await Hide(thesis, 1);
        ListingVisibilityResult staleRestore = await Restore(thesis, 1);

        // Assert
        stale.ShouldBe(ListingVisibilityResult.Stale);
        staleRestore.ShouldBe(ListingVisibilityResult.Stale);
        (await ListedAsync(thesis.Instrument)).ShouldBe([thesis.Id]);
    }

    [Fact]
    public async Task GivenAHideAtSomeGeneration_WhenTheSameDecisionArrivesAtALaterOne_ThenItIsRecordedAndOlderOrConflictingDecisionsAreRefused()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Hide(thesis, 1);

        // Act
        ListingVisibilityResult later = await Hide(thesis, 3);
        ListingVisibilityResult older = await Restore(thesis, 2);
        ListingVisibilityResult conflicting = await Restore(thesis, 3);
        ListingVisibilityResult same = await Hide(thesis, 3);
        ListingVisibilityResult newer = await Restore(thesis, 4);

        // Assert: one generation means one decision; the other one, read from a mixed snapshot, is refused.
        later.ShouldBe(ListingVisibilityResult.Applied);
        older.ShouldBe(ListingVisibilityResult.Stale);
        conflicting.ShouldBe(ListingVisibilityResult.Stale);
        same.ShouldBe(ListingVisibilityResult.Unchanged);
        newer.ShouldBe(ListingVisibilityResult.Applied);
        (await ListedAsync(thesis.Instrument)).ShouldBe([thesis.Id]);
    }

    [Fact]
    public async Task GivenAThesisHiddenAndRestored_WhenItsPublishIsReplayedAndHiddenAndRestoredAgain_ThenItKeepsItsFirstListingTime()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        DateTimeOffset listed = (await ListedEntriesAsync(thesis.Instrument)).Single().ListedAt;
        await Hide(thesis, 1);
        await Restore(thesis, 2);
        await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);

        // Act: an already-listed thesis's replay, then another ban and overturn.
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Hide(thesis, 3);
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Restore(thesis, 4);

        // Assert
        (await ListedEntriesAsync(thesis.Instrument)).Single().ListedAt.ShouldBe(listed);
    }

    [Fact]
    public async Task GivenHidesRacingFirstPublishes_WhenAllFinish_ThenNoHiddenThesisIsListed()
    {
        // Arrange: each thesis is hidden while its first publish (and a replay) runs, in no set order.
        InstrumentRef instrument = NewInstrument();
        Thesis[] theses = [.. Enumerable.Range(0, 6).Select(_ => Samples.Thesis(instrument: instrument))];

        // Act
        await Task.WhenAll(theses.SelectMany(t => new Task[]
        {
            Task.Run(() => Store.PublishAsync(t, Samples.Hash(t.Id.ToString()), Ct), Ct),
            Task.Run(() => Hide(t, 1), Ct),
            Task.Run(() => Store.PublishAsync(t, Samples.Hash(t.Id.ToString()), Ct), Ct),
        }));

        // Assert
        (await ListedAsync(instrument)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenRestoresRacingReplays_WhenAllFinish_ThenEveryThesisIsListedOnce()
    {
        // Arrange
        InstrumentRef instrument = NewInstrument();
        Thesis[] theses = [.. Enumerable.Range(0, 6).Select(_ => Samples.Thesis(instrument: instrument))];
        foreach (Thesis thesis in theses)
        {
            await Store.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
            await Hide(thesis, 1);
        }

        // Act
        await Task.WhenAll(theses.SelectMany(t => new Task[]
        {
            Task.Run(() => Restore(t, 2), Ct),
            Task.Run(() => Store.PublishAsync(t, Samples.Hash(t.Id.ToString()), Ct), Ct),
        }));

        // Assert
        (await ListedAsync(instrument)).OrderBy(id => id).ShouldBe(theses.Select(t => t.Id).OrderBy(id => id));
    }

    private static InstrumentRef NewInstrument() => InstrumentRef.Create(Samples.NewMarket(), "KO");

    private Task<ListingVisibilityResult> Hide(Thesis thesis, long generation) =>
        Store.SetInstrumentListingVisibilityAsync(thesis, true, generation, Ct);

    private Task<ListingVisibilityResult> Restore(Thesis thesis, long generation) =>
        Store.SetInstrumentListingVisibilityAsync(thesis, false, generation, Ct);

    private async Task<List<Listed<Thesis>>> ListedEntriesAsync(InstrumentRef instrument) =>
        [.. await Equivalence.ReadAllAsync(t => Store.ListByInstrumentAsync(instrument, 2, t, Ct))];

    private async Task<List<QxId>> ListedAsync(InstrumentRef instrument) =>
        [.. (await Equivalence.ReadAllAsync(t => Store.ListByInstrumentAsync(instrument, 2, t, Ct))).Select(l => l.Item.Id)];
}
