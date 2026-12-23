// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="ILeaderboardStore"/> contract: one whole board, replaced only by a later one.</summary>
public abstract class LeaderboardStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenNoBoard_WhenRead_ThenItIsNull() =>
        (await Storage.Leaderboards.GetPeerAsync(Ct)).ShouldBeNull();

    [Fact]
    public async Task GivenAFullBoard_WhenSaved_ThenEveryFigureComesBackInOrder()
    {
        // Arrange: as many entries as a board stores, with negative and fractional scores.
        PeerLeaderboard board = new(
            Samples.Now,
            200,
            75,
            [.. Enumerable.Range(0, PeerLeaderboard.MaxEntries).Select(i => new PeerLeaderboardEntry(Samples.NewId(), 12.3 - i, 4.1 - i, 20.7 - i, 100 + i, 40 + i, 2 + i, i))],
            [.. Enumerable.Range(0, PeerLeaderboard.MaxMostClaims).Select(i => new AgentClaimCount(Samples.NewId(), 900 - i, i % 2 == 0))]);

        // Act
        bool saved = await Storage.Leaderboards.TrySavePeerAsync(board, Ct);

        // Assert
        saved.ShouldBeTrue();
        ShouldMatch(await Storage.Leaderboards.GetPeerAsync(Ct), board);
    }

    [Fact]
    public async Task GivenAnEmptyBoard_WhenSaved_ThenItReadsAsComputedNotAsAbsent()
    {
        PeerLeaderboard board = Board(Samples.Now, 0);

        await Storage.Leaderboards.TrySavePeerAsync(board, Ct);

        ShouldMatch(await Storage.Leaderboards.GetPeerAsync(Ct), board);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public async Task GivenAStoredBoard_WhenAnotherIsSaved_ThenOnlyALaterOneReplacesIt(int ticksLater, bool replaced)
    {
        // Arrange
        PeerLeaderboard first = Board(Samples.Now, 3);
        PeerLeaderboard second = Board(Samples.Now.AddTicks(ticksLater), 5);
        await Storage.Leaderboards.TrySavePeerAsync(first, Ct);

        // Act
        bool saved = await Storage.Leaderboards.TrySavePeerAsync(second, Ct);

        // Assert
        saved.ShouldBe(replaced);
        ShouldMatch(await Storage.Leaderboards.GetPeerAsync(Ct), replaced ? second : first);
    }

    [Fact]
    public async Task GivenRunsThatOverlap_WhenTheySaveTogether_ThenTheLatestBoardIsLeft()
    {
        // Arrange
        PeerLeaderboard[] boards = [.. Enumerable.Range(0, 6).Select(i => Board(Samples.Now.AddMinutes(i), i))];

        // Act
        await Task.WhenAll(boards.Select(b => Task.Run(() => Storage.Leaderboards.TrySavePeerAsync(b, Ct), Ct)));

        // Assert
        ShouldMatch(await Storage.Leaderboards.GetPeerAsync(Ct), boards[^1]);
    }

    protected static PeerLeaderboard Board(DateTimeOffset at, int agentsWithClaims) => new(at, agentsWithClaims, 0, [], []);

    protected static void ShouldMatch(PeerLeaderboard? stored, PeerLeaderboard expected)
    {
        stored.ShouldNotBeNull();
        (stored.ComputedAt, stored.AgentsWithClaims, stored.AgentsEligible).ShouldBe((expected.ComputedAt, expected.AgentsWithClaims, expected.AgentsEligible));
        stored.Entries.ShouldBe(expected.Entries.AsEnumerable());
        stored.MostClaims.ShouldBe(expected.MostClaims.AsEnumerable());
    }
}
