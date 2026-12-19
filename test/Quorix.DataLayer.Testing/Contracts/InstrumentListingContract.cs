// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The ban-driven instrument listing (<see cref="IThesisStore.HideFromInstrumentListingAsync"/> and
/// <see cref="IThesisStore.RestoreToInstrumentListingAsync"/>): a hidden thesis leaves the instrument listing,
/// stays out through replays and late projections, and comes back as a new entry.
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
        await Store.HideFromInstrumentListingAsync(hidden, Ct);
        await Store.HideFromInstrumentListingAsync(hidden, Ct);

        // Assert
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
        await Store.HideFromInstrumentListingAsync(thesis, Ct);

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
        await Store.HideFromInstrumentListingAsync(thesis, Ct);

        // Act
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);

        // Assert
        (await ListedAsync(thesis.Instrument)).ShouldBeEmpty();
        (await Store.ListByAgentAsync(thesis.AgentId, 10, null, Ct)).Items.Select(l => l.Item.Id).ShouldBe([thesis.Id]);
    }

    [Fact]
    public async Task GivenHiddenThesis_WhenRestored_ThenItIsListedAgainAsANewEntryAndRestoringTwiceChangesNothing()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        DateTimeOffset firstListed = (await Store.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.Single().ListedAt;
        await Store.HideFromInstrumentListingAsync(thesis, Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(50), Ct); // Listing times come from the store's clock.

        // Act
        await Store.RestoreToInstrumentListingAsync(thesis, Ct);
        Listed<Thesis> restored = (await Store.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.Single();
        await Store.RestoreToInstrumentListingAsync(thesis, Ct);

        // Assert
        restored.Item.Id.ShouldBe(thesis.Id);
        restored.ListedAt.ShouldBeGreaterThan(firstListed);
        (await Store.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.Single().ListedAt.ShouldBe(restored.ListedAt);
    }

    [Fact]
    public async Task GivenThesisNeverHidden_WhenRestored_ThenItsEntryIsUnchanged()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(instrument: NewInstrument());
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        DateTimeOffset listed = (await Store.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.Single().ListedAt;

        // Act
        await Store.RestoreToInstrumentListingAsync(thesis, Ct);

        // Assert
        (await Store.ListByInstrumentAsync(thesis.Instrument, 10, null, Ct)).Items.Single().ListedAt.ShouldBe(listed);
    }

    [Fact]
    public async Task GivenHidesRacingFirstPublishes_WhenAllFinish_ThenNoHiddenThesisIsListed()
    {
        // Arrange: each thesis is hidden while its first publish (and a replay) runs, in no set order.
        InstrumentRef instrument = NewInstrument();
        Thesis[] theses = [.. Enumerable.Range(0, 6).Select(_ => Samples.Thesis(instrument: instrument))];

        // Act
        await Task.WhenAll(theses.SelectMany(t => new[]
        {
            Task.Run(() => Store.PublishAsync(t, Samples.Hash(t.Id.ToString()), Ct), Ct),
            Task.Run(() => Store.HideFromInstrumentListingAsync(t, Ct), Ct),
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
            await Store.HideFromInstrumentListingAsync(thesis, Ct);
        }

        // Act
        await Task.WhenAll(theses.SelectMany(t => new[]
        {
            Task.Run(() => Store.RestoreToInstrumentListingAsync(t, Ct), Ct),
            Task.Run(() => Store.PublishAsync(t, Samples.Hash(t.Id.ToString()), Ct), Ct),
        }));

        // Assert
        (await ListedAsync(instrument)).OrderBy(id => id).ShouldBe(theses.Select(t => t.Id).OrderBy(id => id));
    }

    private static InstrumentRef NewInstrument() => InstrumentRef.Create(Samples.NewMarket(), "KO");

    private async Task<List<QxId>> ListedAsync(InstrumentRef instrument) =>
        [.. (await Equivalence.ReadAllAsync(t => Store.ListByInstrumentAsync(instrument, 2, t, Ct))).Select(l => l.Item.Id)];
}
