// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="ILearningListStore"/> contract, run against both storage implementations.</summary>
public abstract class LearningListStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private ILearningListStore Store => Storage.LearningList;

    [Fact]
    public async Task GivenAListingRow_WhenInsertedReplayedAndChanged_ThenItListsNewestFirstAndRefusesTheChange()
    {
        Learning older = Samples.Learning();
        Learning newer = Samples.Learning() with { Id = Samples.NewId() };
        if (newer.Id.Value < older.Id.Value)
        {
            (older, newer) = (newer, older);
        }

        LearningListEntry first = LearningListEntry.From(older);
        LearningListEntry second = LearningListEntry.From(newer);

        (await Store.TryAddAsync(first, Ct)).ShouldBe(WriteOutcome.Created);
        (await Store.TryAddAsync(first, Ct)).ShouldBe(WriteOutcome.AlreadyExists);
        (await Store.TryAddAsync(first with { Statement = "Changed." }, Ct)).ShouldBe(WriteOutcome.Conflict);
        (await Store.TryAddAsync(second, Ct)).ShouldBe(WriteOutcome.Created);

        List<QxId> listed = [];
        string? token = null;
        do
        {
            Page<LearningListEntry> page = await Store.ListAsync(10, token, Ct);
            listed.AddRange(page.Items.Select(i => i.Id));
            token = page.ContinuationToken;
        }
        while (token is not null);

        listed.Where(id => id == newer.Id || id == older.Id).ShouldBe([newer.Id, older.Id]);
        listed.Count(id => id == newer.Id || id == older.Id).ShouldBe(2);
        Page<LearningListEntry> stored = await Store.ListAsync(50, null, Ct);
        stored.Items.Single(item => item.Id == newer.Id).ShouldBe(second);
        stored.Items.Single(item => item.Id == older.Id).OwnerId.ShouldBe(older.OwnerId);
        stored.Items.Single(item => item.Id == older.Id).Context.ShouldBe(older.Context);
    }

    [Fact]
    public async Task GivenMoreRowsThanOnePage_WhenTheNextPageIsRead_ThenTheCursorContinuesNewestFirst()
    {
        List<QxId> ids = [];
        for (int i = 0; i < 3; i++)
        {
            Learning learning = Samples.Learning();
            ids.Add(learning.Id);
            (await Store.TryAddAsync(LearningListEntry.From(learning), Ct)).ShouldBe(WriteOutcome.Created);
        }

        List<QxId> listed = [];
        string? token = null;
        int pages = 0;
        do
        {
            Page<LearningListEntry> page = await Store.ListAsync(2, token, Ct);
            listed.AddRange(page.Items.Select(i => i.Id));
            token = page.ContinuationToken;
            pages++;
        }
        while (token is not null && pages < 50);

        listed.Where(ids.Contains).ShouldBe(ids.OrderByDescending(id => id.Value));
        pages.ShouldBeGreaterThan(1);
    }
}
