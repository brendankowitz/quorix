// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>Range reads when the service answers in parts, which Azurite never does.</summary>
public sealed class TablePagingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenARangeInAsManyPagesAsAllowed_WhenItIsTaken_ThenEveryRowIsReturned()
    {
        PartsTable table = new([], ["a"], ["b"]);

        List<TableEntity> rows = await table.TakeRangeAsync("p", "a", "z", 10, Ct, maxPages: 3);

        rows.Select(r => r.RowKey).ShouldBe(["a", "b"]);
    }

    [Fact]
    public async Task GivenARangeInMorePagesThanAllowed_WhenItIsTaken_ThenItFailsAfterThoseInsteadOfReturningAPart()
    {
        PartsTable table = new(["a"], [], [], ["b"]);

        await Should.ThrowAsync<TimeoutException>(() => table.TakeRangeAsync("p", "a", "z", 10, Ct, maxPages: 3));

        table.Read.ShouldBe(3);
    }

    [Fact]
    public async Task GivenEnoughRowsOnTheLastAllowedPage_WhenARangeIsTaken_ThenTheRestIsNotRead()
    {
        PartsTable table = new([], ["a"], ["b", "c"], ["d"]);

        List<TableEntity> rows = await table.TakeRangeAsync("p", "a", "z", 2, Ct, maxPages: 3);

        rows.Select(r => r.RowKey).ShouldBe(["a", "b"]);
        table.Read.ShouldBe(3);
    }

    [Theory]
    [InlineData("words")]
    [InlineData("handles")]
    [InlineData("thesis")]
    public async Task GivenAServiceThatOnlySendsEmptyPages_WhenASearchReadsStorage_ThenTheReadEndsAndFails(string read)
    {
        PartsTable table = new([.. Enumerable.Repeat(Array.Empty<string>(), 50)]);
        StorageTables tables = new(new PartsService(table), string.Empty);

        await Should.ThrowAsync<TimeoutException>(async () => _ = read switch
        {
            "words" => (object?)await new AzureSearchWordStore(tables).ListAsync("1:copper", null, 50, Ct),
            "handles" => await new AzureAgentStore(tables).ListHandlesAsync("fox", 50, Ct),
            _ => await new AzureThesisStore(tables).GetAsync(Samples.NewId(), 1, Ct),
        });

        table.Read.ShouldBe(TablePaging.SearchPages);
    }

    private sealed class PartsService(TableClient table) : TableServiceClient
    {
        public override TableClient GetTableClient(string tableName) => table;
    }

    /// <summary>A table that answers any query with the given pages of row keys, and counts the pages read.</summary>
    private sealed class PartsTable(params string[][] parts) : TableClient
    {
        public int Read { get; private set; }

        public override string Name => "Parts";

        public override AsyncPageable<T> QueryAsync<T>(string? filter = null, int? maxPerPage = null, IEnumerable<string>? select = null, CancellationToken cancellationToken = default) =>
            AsyncPageable<T>.FromPages(Pages<T>());

        private IEnumerable<Azure.Page<T>> Pages<T>()
            where T : notnull
        {
            for (int i = 0; i < parts.Length; i++)
            {
                Read++;
                T[] rows = [.. parts[i].Select(key => (T)(object)new TableEntity("p", key))];
                yield return Azure.Page<T>.FromValues(rows, i + 1 < parts.Length ? "more" : null, null!);
            }
        }
    }
}
