// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Domain.Tests.Storage;

public sealed class PeerLeaderboardTests
{
    private static readonly PeerLeaderboardEntry Entry = new(new QxId(1), 5, 2, 8, 30, 10, 4);

    [Theory]
    [InlineData(5, 6, 8, 30, 10, 4)]
    [InlineData(9, 2, 8, 30, 10, 4)]
    [InlineData(double.NaN, 2, 8, 30, 10, 4)]
    [InlineData(5, double.NegativeInfinity, 8, 30, 10, 4)]
    [InlineData(5, 2, double.PositiveInfinity, 30, 10, 4)]
    [InlineData(5, 2, 8, 30, 31, 4)]
    [InlineData(5, 2, 8, 30, 10, 11)]
    [InlineData(5, 2, 8, 30, 10, 1)]
    public void GivenFiguresThatContradictEachOther_WhenAnEntryIsMade_ThenItIsRefused(
        double score, double low, double high, int claims, int compared, int observations) =>
        Should.Throw<ArgumentException>(() => new PeerLeaderboardEntry(new QxId(1), score, low, high, claims, compared, observations));

    [Theory]
    [InlineData(61, 0, 100, 100)]
    [InlineData(1, 11, 100, 100)]
    [InlineData(2, 0, 100, 1)]
    [InlineData(1, 0, 1, 2)]
    [InlineData(0, 2, 1, 0)]
    public void GivenTooManyEntriesOrTotalsBelowThem_WhenABoardIsMade_ThenItIsRefused(int entries, int mostClaims, int withClaims, int eligible) =>
        Should.Throw<ArgumentException>(() => new PeerLeaderboard(
            DateTimeOffset.UnixEpoch, withClaims, eligible, [.. Enumerable.Repeat(Entry, entries)], [.. Enumerable.Repeat(new AgentClaimCount(new QxId(1), 30), mostClaims)]));

    [Fact]
    public void GivenANegativeClaimCount_WhenItIsMade_ThenItIsRefused() =>
        Should.Throw<ArgumentOutOfRangeException>(() => new AgentClaimCount(new QxId(1), -1));

    [Fact]
    public void GivenAFullBoard_WhenItIsMade_ThenItIsAccepted() =>
        new PeerLeaderboard(DateTimeOffset.UnixEpoch, 60, 60, [.. Enumerable.Repeat(Entry, 60)], [.. Enumerable.Repeat(new AgentClaimCount(new QxId(1), 30), 10)])
            .Entries.Length.ShouldBe(PeerLeaderboard.MaxEntries);
}
