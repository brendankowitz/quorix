// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IEnforcementListStore"/> contract, run against both storage implementations.</summary>
public abstract class EnforcementListStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    // A different far-future week for every use, so rows of other tests in the same table are out of range.
    private static int _weeks;

    protected DateTimeOffset Monday { get; } = new DateTimeOffset(2100, 1, 4, 0, 0, 0, TimeSpan.Zero).AddDays(7 * 4 * Interlocked.Increment(ref _weeks));

    protected static EnforcementListEntry Entry(DateTimeOffset listing, QxId? ownerId = null, int sequence = 0) =>
        new(QxId.Create(listing.ToUnixTimeMilliseconds(), 0, sequence), Samples.NewId(), new NodeRef(NodeType.Agent, Samples.NewId()), SanctionStep.Suspension, ownerId, Samples.Now);

    [Fact]
    public async Task GivenAListedAction_WhenItIsAddedAgainWithAnotherOwnerAndTime_ThenTheFirstRowStays()
    {
        EnforcementListEntry entry = Entry(Monday, Samples.NewId());

        WriteOutcome first = await Storage.EnforcementList.TryAddAsync(entry, Ct);
        WriteOutcome again = await Storage.EnforcementList.TryAddAsync(entry with { OwnerId = null, ListedAt = entry.ListedAt.AddDays(30) }, Ct);

        (first, again).ShouldBe((WriteOutcome.Created, WriteOutcome.AlreadyExists));
        (await ReadAsync(Monday, Monday.AddDays(7))).ShouldBe([entry]);
    }

    [Fact]
    public async Task GivenManyConcurrentAddsOfOneAction_WhenTheyRace_ThenExactlyOneCreatesTheRow()
    {
        EnforcementListEntry entry = Entry(Monday);

        WriteOutcome[] outcomes = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Storage.EnforcementList.TryAddAsync(entry, Ct), Ct)));

        outcomes.Count(o => o == WriteOutcome.Created).ShouldBe(1);
        outcomes.Count(o => o == WriteOutcome.AlreadyExists).ShouldBe(outcomes.Length - 1);
    }

    [Fact]
    public async Task GivenRowsAtTheEdgesOfAWeek_WhenTheWeekIsListedInSmallPages_ThenOnlyItsRowsComeLatestFirst()
    {
        // Arrange: the first and last possible ID of the week, and the nearest ones outside it.
        DateTimeOffset next = Monday.AddDays(7);
        EnforcementListEntry before = Entry(Monday.AddMilliseconds(-1), sequence: QxId.MaxSequence);
        EnforcementListEntry first = Entry(Monday);
        EnforcementListEntry middle = Entry(Monday.AddDays(3));
        EnforcementListEntry last = Entry(next.AddMilliseconds(-1), sequence: QxId.MaxSequence);
        EnforcementListEntry after = Entry(next);
        foreach (EnforcementListEntry entry in new[] { middle, after, first, before, last })
        {
            await Storage.EnforcementList.TryAddAsync(entry, Ct);
        }

        // Act and assert
        (await ReadAsync(Monday, next)).ShouldBe([last, middle, first]);
        (await ReadAsync(DateTimeOffset.UnixEpoch, next)).Where(e => e.ListingId >= before.ListingId).ShouldBe([last, middle, first, before]);
    }

    [Fact]
    public async Task GivenATokenFromAnotherRange_WhenTheListingIsRead_ThenItIsRejected()
    {
        await Storage.EnforcementList.TryAddAsync(Entry(Monday), Ct);
        await Storage.EnforcementList.TryAddAsync(Entry(Monday.AddDays(1)), Ct);
        string token = (await Storage.EnforcementList.ListAsync(Monday, Monday.AddDays(7), 1, null, Ct)).ContinuationToken.ShouldNotBeNull();

        await Should.ThrowAsync<ArgumentException>(() => Storage.EnforcementList.ListAsync(Monday, Monday.AddDays(14), 1, token, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Storage.EnforcementList.ListAsync(Monday, Monday.AddDays(7), 1, "not-a-token", Ct));
    }

    private async Task<List<EnforcementListEntry>> ReadAsync(DateTimeOffset from, DateTimeOffset before) =>
        [.. (await Equivalence.ReadAllAsync(t => Storage.EnforcementList.ListAsync(from, before, 2, t, Ct))).Select(r => r.Entry.ShouldNotBeNull())];
}
