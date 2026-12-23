// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>What only the Azure tables can hold: a board in another layout, and damaged rows.</summary>
public sealed class AzureLeaderboardLayoutTests(AzuriteFixture fixture)
{
    private readonly string _partition = "peer-" + Samples.Unique();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AzureLeaderboardStore Store => new(fixture.Tables, _partition);

    [Fact]
    public async Task GivenABoardInAnotherLayout_WhenRead_ThenItIsNotComputedUntilALaterRunReplacesIt()
    {
        // Arrange: a layout this version does not know, with a column it would call malformed.
        await PlantAsync(row =>
        {
            row["f"] = 2;
            row["e"] = "not json";
        });

        // Act
        PeerLeaderboard? unknown = await Store.GetPeerAsync(Ct);
        bool older = await Store.TrySavePeerAsync(Board(Samples.Now.AddMinutes(-1)), Ct);
        bool later = await Store.TrySavePeerAsync(Board(Samples.Now.AddMinutes(1)), Ct);

        // Assert
        unknown.ShouldBeNull();
        older.ShouldBeFalse("an older run never replaces a newer board, whatever its layout");
        later.ShouldBeTrue();
        (await Store.GetPeerAsync(Ct)).ShouldNotBeNull().ComputedAt.ShouldBe(Samples.Now.AddMinutes(1));
    }

    [Theory]
    [InlineData("e", "not json")]
    [InlineData("e", """[{"a":"nope","s":1,"l":0,"h":2,"c":30,"p":30,"o":2}]""")]
    [InlineData("e", """[{"a":"0000000000001","s":5,"l":0,"h":2,"c":30,"p":30,"o":2}]""")]
    [InlineData("e", """[{"a":"0000000000001","s":1,"l":0,"h":2,"c":30,"p":29,"o":2}]""")]
    [InlineData("e", null)]
    [InlineData("e", "")]
    [InlineData("m", """[{"c":3,"e":false}]""")]
    [InlineData("m", """[{"a":"0000000000001","c":-1,"e":false}]""")]
    [InlineData("m", """[{"a":"0000000000001","c":3}]""")]
    [InlineData("m", """[{"a":"0000000000001","c":3,"e":1}]""")]
    [InlineData("m", null)]
    [InlineData("m", "")]
    [InlineData("a", -1)]
    [InlineData("g", "text")]
    [InlineData("f", "text")]
    [InlineData("t", null)]
    public async Task GivenADamagedBoard_WhenRead_ThenItIsADataFaultAndANewRunRepairsIt(string column, object? value)
    {
        // Arrange: totals that allow an agent in either list, so that only the damaged column is at fault.
        await PlantAsync(row =>
        {
            (row["a"], row["g"]) = (9, 9);
            row[column] = value;
        });

        // Act / Assert
        await Should.ThrowAsync<InvalidDataException>(() => Store.GetPeerAsync(Ct));
        (await Store.TrySavePeerAsync(Board(Samples.Now.AddMinutes(1)), Ct)).ShouldBeTrue();
        (await Store.GetPeerAsync(Ct)).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("e", """{"a":"0000000000001","s":1,"l":0,"h":2,"c":30,"p":30,"o":2}""")]
    [InlineData("m", """{"a":"0000000000001","c":3,"e":true}""")]
    public async Task GivenABoardWithAnAgentTwice_WhenRead_ThenItIsADataFault(string column, string agent)
    {
        // Arrange
        Task PlantAgentAsync(string list) => PlantAsync(row => (row["a"], row["g"], row[column]) = (9, 9, list));
        await PlantAgentAsync($"[{agent}]");
        (await Store.GetPeerAsync(Ct)).ShouldNotBeNull();
        await PlantAgentAsync($"[{agent},{agent}]");

        // Act / Assert
        await Should.ThrowAsync<InvalidDataException>(() => Store.GetPeerAsync(Ct));
    }

    [Theory]
    [InlineData(1, 0, false)] // the ranked one first
    [InlineData(0, 1, true)]
    [InlineData(2, 1, false)]
    [InlineData(1, 2, true)]
    [InlineData(1, 1, false)] // the same low end, by ID
    [InlineData(-2, -1, false)] // neither has a rank, by ID
    public async Task GivenABoardOutOfOrder_WhenRead_ThenItIsADataFault(int firstLow, int secondLow, bool damaged)
    {
        // Arrange
        static string Entry(int id, int low) => $$"""{"a":"000000000000{{id}}","s":5,"l":{{low}},"h":9,"c":30,"p":30,"o":2}""";
        await PlantAsync(row => (row["a"], row["g"], row["e"]) = (9, 9, $"[{Entry(1, firstLow)},{Entry(2, secondLow)}]"));

        // Act / Assert
        if (damaged)
        {
            await Should.ThrowAsync<InvalidDataException>(() => Store.GetPeerAsync(Ct));
        }
        else
        {
            (await Store.GetPeerAsync(Ct)).ShouldNotBeNull().Entries.Length.ShouldBe(2);
        }
    }

    [Theory]
    [InlineData(29, 1, false)]
    [InlineData(5, 5, false)]
    [InlineData(1, 29, true)]
    public async Task GivenClaimCountsOutOfOrder_WhenRead_ThenTheBoardIsADataFault(int first, int second, bool damaged)
    {
        // Arrange: the higher ID first, since equal counts may come in any order.
        await PlantAsync(row => (row["a"], row["m"]) = (9, $$"""[{"a":"0000000000002","c":{{first}},"e":false},{"a":"0000000000001","c":{{second}},"e":false}]"""));

        // Act / Assert
        if (damaged)
        {
            await Should.ThrowAsync<InvalidDataException>(() => Store.GetPeerAsync(Ct));
        }
        else
        {
            (await Store.GetPeerAsync(Ct)).ShouldNotBeNull().MostClaims.Select(c => c.Claims).ShouldBe([first, second]);
        }
    }

    [Theory]
    [InlineData(1, 1, false)] // one agent in both lists
    [InlineData(2, 2, false)]
    [InlineData(2, 1, true)] // two agents, one in each list
    public async Task GivenListsThatNameMoreAgentsThanTheTotal_WhenRead_ThenTheBoardIsADataFault(int mostClaims, int withClaims, bool damaged)
    {
        // Arrange
        await PlantAsync(row => (row["a"], row["g"], row["e"], row["m"]) = (
            withClaims, 1, """[{"a":"0000000000001","s":1,"l":0,"h":2,"c":30,"p":30,"o":2}]""", $$"""[{"a":"000000000000{{mostClaims}}","c":30,"e":{{(mostClaims == 1 ? "true" : "false")}}}]"""));

        // Act / Assert
        if (damaged)
        {
            await Should.ThrowAsync<InvalidDataException>(() => Store.GetPeerAsync(Ct));
        }
        else
        {
            (await Store.GetPeerAsync(Ct)).ShouldNotBeNull().AgentsWithClaims.ShouldBe(withClaims);
        }
    }

    [Fact]
    public async Task GivenEqualEntriesOutOfIdOrder_WhenRead_ThenTheBoardIsADataFault()
    {
        // Arrange
        static string Entry(int id) => $$"""{"a":"000000000000{{id}}","s":5,"l":-1,"h":9,"c":30,"p":30,"o":2}""";
        await PlantAsync(row => (row["a"], row["g"], row["e"]) = (9, 9, $"[{Entry(2)},{Entry(1)}]"));

        // Act / Assert
        await Should.ThrowAsync<InvalidDataException>(() => Store.GetPeerAsync(Ct));
    }

    [Fact]
    public async Task GivenDamagedContributionRows_WhenAnInstrumentIsListed_ThenTheyAreNamedAndTheRestAreRead()
    {
        // Arrange: one good row, one with a key that is not a contribution's, two that spell the good row's key another way, one without its verdict, and three with a column of another type.
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "D" + Samples.Unique(4).ToUpperInvariant());
        AzureTrackRecordStore store = new(fixture.Tables);
        InstrumentContribution good = new(Samples.NewId(), new VersionRef(Samples.NewId(), 1), Samples.NewId(), ClaimContribution.Full(Verdict.Supported, new Probability(7_000)));
        await store.ApplyToInstrumentAsync(instrument, good.AgentId, good.Thesis, good.ClaimId, good.Contribution, false, 1, Ct);
        string partition = $"tr:i:{StorageKeys.InstrumentPartition(instrument)}";
        string noVerdict = $"m:{Samples.NewId()}:{Samples.NewId()}:000001:{Samples.NewId()}";
        string badKey = "m:not-a-contribution";
        await fixture.Tables.Aggregates.AddEntityAsync(new TableEntity(partition, noVerdict) { ["p"] = 5_000, ["w"] = 1_000 }, Ct);
        await fixture.Tables.Aggregates.AddEntityAsync(new TableEntity(partition, badKey) { ["v"] = 1, ["p"] = 5_000, ["w"] = 1_000 }, Ct);

        string goodKey = $"m:{good.AgentId}:{good.Thesis.Id}:000001:{good.ClaimId}";
        string[] otherSpellings = [goodKey.Replace(":000001:", ":0000001:", StringComparison.Ordinal), "m" + goodKey[1..].ToLowerInvariant()];
        foreach (string key in otherSpellings)
        {
            await fixture.Tables.Aggregates.AddEntityAsync(new TableEntity(partition, key) { ["v"] = 1, ["p"] = 5_000, ["w"] = 1_000 }, Ct);
        }

        List<string> wrongType = [];
        foreach (string column in (string[])["v", "p", "w"])
        {
            string key = $"m:{Samples.NewId()}:{Samples.NewId()}:000001:{Samples.NewId()}";
            await fixture.Tables.Aggregates.AddEntityAsync(new TableEntity(partition, key) { ["v"] = 1, ["p"] = 5_000, ["w"] = 1_000, [column] = "text" }, Ct);
            wrongType.Add(key);
        }

        // Act
        InstrumentContributionPage page = await store.ListInstrumentContributionsAsync(instrument, 100, null, Ct);

        // Assert
        page.Items.ShouldBe([good]);
        page.Damaged.ShouldBe([noVerdict, badKey, .. otherSpellings, .. wrongType], ignoreOrder: true);
    }

    private static PeerLeaderboard Board(DateTimeOffset at) => new(at, 0, 0, [], []);

    private async Task PlantAsync(Action<TableEntity> change)
    {
        await Store.TrySavePeerAsync(Board(Samples.Now), Ct);
        TableEntity row = (await fixture.Tables.Leaderboards.GetEntityAsync<TableEntity>(_partition, AzureLeaderboardStore.CurrentRow, cancellationToken: Ct)).Value;
        change(row);
        await fixture.Tables.Leaderboards.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, Ct);
    }
}
