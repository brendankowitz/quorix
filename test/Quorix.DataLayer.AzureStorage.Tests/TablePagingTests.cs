// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Mapping;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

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
            "handles" => await new AzureAgentStore(tables).ListClaimedHandlesAsync("fox", 50, Ct),
            _ => await new AzureThesisStore(tables).GetBoundedAsync(Samples.NewId(), null, Ct),
        });

        table.Read.ShouldBe(TablePaging.SearchPages);
    }

    [Theory]
    [InlineData("history")]
    [InlineData("list")]
    [InlineData("recount")]
    [InlineData("close")]
    public async Task GivenAServiceThatOnlySendsEmptyPages_WhenAttestationsAreRead_ThenTheReadEndsAndFails(string read)
    {
        PartsTable table = new([.. Enumerable.Repeat(Array.Empty<string>(), 50)]) { Head = new TableEntity("p", "~x") { ["x"] = true } };
        AzureAttestationStore store = new(new StorageTables(new PartsService(table), string.Empty));
        QxId claim = Samples.NewId();

        await Should.ThrowAsync<TimeoutException>(async () => _ = read switch
        {
            "history" => (object?)await store.GetAsync(claim, Samples.NewId(), Ct),
            "list" => await store.ListAsync(claim, 25, null, Ct),
            "recount" => await store.RecountAsync(claim, 25, (_, _, _) => Task.FromResult((true, 1L)), Ct),
            _ => await store.CloseAsync(claim, Ct),
        });

        table.Read.ShouldBe(TablePaging.SearchPages);
    }

    [Theory]
    [InlineData(IAgentStore.MaxHandleRows - 1, 1, 2)]
    [InlineData(IAgentStore.MaxHandleRows, 0, 1)]
    public async Task GivenManyReservationsBeforeAClaimedHandle_WhenHandlesAreListed_ThenABoundedNumberOfRowsIsRead(int reservations, int found, int pages)
    {
        PartsTable table = new([.. Enumerable.Range(0, reservations).Select(i => $"{PartsTable.Reserved}{i:D4}")], ["fox_z"]);

        IReadOnlyList<HandleHolder> handles = await new AzureAgentStore(new StorageTables(new PartsService(table), string.Empty)).ListClaimedHandlesAsync("fox", 1, Ct);

        handles.Count(h => h.Handle == "fox_z").ShouldBe(found);
        handles.Count.ShouldBe(found);
        table.Read.ShouldBe(pages);
    }

    [Fact]
    public async Task GivenAThesisBehindManyRows_WhenItIsRead_ThenNeitherReadLosesAClaim()
    {
        Thesis thesis = Samples.Thesis(claims: 1);
        string version = StorageKeys.VersionRow(1);
        TableEntity[] first = [ThesisEntities.Version(thesis, Samples.Hash("v1")), .. Enumerable.Range(0, 999).Select(i => new TableEntity("p", $"{version}:a{i:D4}"))];
        AzureThesisStore store = new(new StorageTables(new PartsService(new PartsTable([first, [.. ThesisEntities.Claims(thesis)]])), string.Empty));

        (await store.GetAsync(thesis.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
        (await store.GetBoundedAsync(thesis.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(20)]
    public async Task GivenAThesisInManyPages_WhenItIsRead_ThenItIsWholeAndOnlyTheBoundedReadStopsAtItsLimit(int pages)
    {
        // Arrange: one row on each page, so the last claim comes with the last page.
        Thesis thesis = Samples.Thesis(claims: pages - 1);
        PartsTable table = new([.. ThesisEntities.Claims(thesis).Prepend(ThesisEntities.Version(thesis, Samples.Hash("v1"))).Select(r => new[] { r })]) { Head = ThesisEntities.Head(thesis.Id, 1) };
        AzureThesisStore store = new(new StorageTables(new PartsService(table), string.Empty));

        // Act and assert
        (await store.GetAsync(thesis.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
        (await store.GetAsync(thesis.Id, 1, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
        table.Read.ShouldBe(pages * 2);
        if (pages <= TablePaging.SearchPages)
        {
            (await store.GetBoundedAsync(thesis.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
        }
        else
        {
            await Should.ThrowAsync<TimeoutException>(() => store.GetBoundedAsync(thesis.Id, null, Ct));
        }

        table.Read.ShouldBe((pages * 2) + Math.Min(pages, TablePaging.SearchPages));
        if (pages > TablePaging.SearchPages)
        {
            await Should.ThrowAsync<TimeoutException>(() => store.GetBoundedAsync(thesis.Id, 1, Ct));
        }
    }

    private sealed class PartsService(TableClient table) : TableServiceClient
    {
        public override TableClient GetTableClient(string tableName) => table;
    }

    /// <summary>A table that answers any query with the given pages of rows, and counts the pages read.</summary>
    private sealed class PartsTable(TableEntity[][] parts) : TableClient
    {
        public PartsTable(params string[][] parts)
            : this([.. parts.Select(p => p.Select(key => key.StartsWith(Reserved, StringComparison.Ordinal) ? new TableEntity("p", key) { ["u"] = 1L } : new TableEntity("p", key)).ToArray())])
        {
        }

        /// <summary>Row keys that start with this are handles nobody has claimed.</summary>
        public const string Reserved = "fox_r";

        public int Read { get; private set; }

        /// <summary>The row any point read returns.</summary>
        public TableEntity Head { get; init; } = ThesisEntities.Head(Samples.NewId(), 1);

        public override string Name => "Parts";

        public override AsyncPageable<T> QueryAsync<T>(string? filter = null, int? maxPerPage = null, IEnumerable<string>? select = null, CancellationToken cancellationToken = default) =>
            AsyncPageable<T>.FromPages(Pages<T>());

        public override Task<NullableResponse<T>> GetEntityIfExistsAsync<T>(string partitionKey, string rowKey, IEnumerable<string>? select = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<NullableResponse<T>>(Response.FromValue((T)(object)Head, null!));

        private IEnumerable<Azure.Page<T>> Pages<T>()
            where T : notnull
        {
            for (int i = 0; i < parts.Length; i++)
            {
                Read++;
                T[] rows = [.. parts[i].Cast<T>()];
                yield return Azure.Page<T>.FromValues(rows, i + 1 < parts.Length ? "more" : null, null!);
            }
        }
    }
}
