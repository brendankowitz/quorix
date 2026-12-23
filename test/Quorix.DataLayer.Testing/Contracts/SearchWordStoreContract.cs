// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="ISearchWordStore"/> contract, run against both storage implementations.</summary>
public abstract class SearchWordStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenAnItemSavedTwice_WhenItsWordIsListed_ThenItHasOneRowWithTheLaterEntry()
    {
        string word = Word();
        SearchEntry first = Entry(NodeType.Strategy, sector: "energy");
        SearchEntry later = first with { Context = Context.Any.With(ContextDimension.Sector, "layer1") };

        await Storage.SearchWords.SaveAsync(first, [word, word], Ct);
        await Storage.SearchWords.SaveAsync(later, [word], Ct);

        (await ListAsync(word)).ShouldHaveSingleItem().Entry.ShouldBe(later);
    }

    [Fact]
    public async Task GivenARowOfALaterVersion_WhenAnOlderOneIsSaved_ThenTheRowStaysAndOtherWordsAreStillWritten()
    {
        (string shared, string dropped) = (Word(), Word());
        SearchEntry older = Entry(NodeType.Strategy, sector: "energy");
        SearchEntry later = older with { Version = 2, Context = Context.Any.With(ContextDimension.Sector, "layer1") };

        await Storage.SearchWords.SaveAsync(later, [shared], Ct);
        await Storage.SearchWords.SaveAsync(older, [shared, dropped], Ct);

        (await ListAsync(shared)).ShouldHaveSingleItem().Entry.ShouldBe(later);
        (await ListAsync(dropped)).ShouldHaveSingleItem().Entry.ShouldBe(older);
    }

    [Fact]
    public async Task GivenSeveralVersionsSavedAtOnce_WhenTheWordIsListed_ThenTheLatestStays()
    {
        string word = Word();
        SearchEntry entry = Entry(NodeType.Strategy);

        await Task.WhenAll(Enumerable.Range(1, 6).Select(v => Storage.SearchWords.SaveAsync(entry with { Version = v }, [word], Ct)));

        (await ListAsync(word)).ShouldHaveSingleItem().Entry!.Version.ShouldBe(6);
    }

    [Theory]
    [InlineData(NodeType.Thesis)]
    [InlineData(NodeType.Strategy)]
    [InlineData(NodeType.Learning)]
    public async Task GivenAnItemOfEachType_WhenItIsListed_ThenEveryFieldComesBackAndOnlyUnderItsWords(NodeType type)
    {
        string[] words = [Word(), Word(), "1:\u043d\u0435\u0444\u0442\u044c" + Samples.Unique()];
        SearchEntry entry = Entry(type, sector: "energy");

        await Storage.SearchWords.SaveAsync(entry, words, Ct);

        foreach (string word in words)
        {
            (await ListAsync(word)).ShouldHaveSingleItem().Entry.ShouldBe(entry);
        }

        (await ListAsync(Word())).ShouldBeEmpty();
        (await ListAsync(words[0][..^1])).ShouldBeEmpty("a word's list holds that word only, not longer ones");
    }

    [Fact]
    public async Task GivenItemsSavedOutOfOrder_WhenReadInSmallSteps_ThenTheyComeNewestFirstWithoutRepeatsOrGaps()
    {
        string word = Word();
        SearchEntry[] entries = [.. Enumerable.Range(0, 7).Select(i => Entry(i % 2 == 0 ? NodeType.Thesis : NodeType.Learning)).OrderBy(e => e.Node.Id.Value)];
        foreach (int i in new[] { 3, 0, 6, 1, 5, 2, 4 })
        {
            await Storage.SearchWords.SaveAsync(entries[i], [word], Ct);
        }

        // Each step starts at the last row of the one before, which is included and dropped.
        List<SearchRow> read = [.. await Storage.SearchWords.ListAsync(word, null, 3, Ct)];
        while (true)
        {
            IReadOnlyList<SearchRow> step = await Storage.SearchWords.ListAsync(word, read[^1].Position, 3, Ct);
            step[0].Position.ShouldBe(read[^1].Position);
            read.AddRange(step.Skip(1));
            if (step.Count < 3)
            {
                break;
            }
        }

        read.Select(r => r.Entry).ShouldBe(entries.Reverse());
        read.Select(r => r.Position).ShouldBeInOrder(SortDirection.Ascending, StringComparer.Ordinal);
    }

    [Fact]
    public async Task GivenTwoWordsOfOneItem_WhenOneListIsReadFromTheOthersPosition_ThenItStartsAtTheSameItemOrTheNextOlder()
    {
        (string common, string rare) = (Word(), Word());
        SearchEntry[] entries = [.. Enumerable.Range(0, 4).Select(_ => Entry(NodeType.Thesis)).OrderByDescending(e => e.Node.Id.Value)];
        foreach (SearchEntry entry in entries)
        {
            await Storage.SearchWords.SaveAsync(entry, [common], Ct);
        }

        await Storage.SearchWords.SaveAsync(entries[2], [rare], Ct);
        SearchEntry between = Entry(NodeType.Thesis);
        await Storage.SearchWords.SaveAsync(between, [rare], Ct);
        IReadOnlyList<SearchRow> rareRows = await ListAsync(rare);

        rareRows.Select(r => r.Entry).ShouldBe([between, entries[2]]);
        (await Storage.SearchWords.ListAsync(common, rareRows[1].Position, 1, Ct)).ShouldHaveSingleItem().Entry.ShouldBe(entries[2]);
        (await Storage.SearchWords.ListAsync(common, rareRows[0].Position, 1, Ct)).ShouldHaveSingleItem().Entry.ShouldBe(entries[0]);
    }

    private static string Word() => "1:w" + Samples.Unique();

    private static SearchEntry Entry(NodeType type, string? sector = null) => new(
        new NodeRef(type, Samples.NewId()),
        1,
        Samples.NewId(),
        type == NodeType.Thesis ? InstrumentRef.Create("CRYPTO", "BTC-USD") : null,
        sector is null ? Context.Any : Context.Any.With(ContextDimension.Sector, sector),
        "v1");

    private Task<IReadOnlyList<SearchRow>> ListAsync(string word) => Storage.SearchWords.ListAsync(word, null, 100, Ct);
}
