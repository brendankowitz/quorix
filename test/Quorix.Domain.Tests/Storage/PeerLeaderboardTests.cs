// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Domain.Tests.Storage;

public sealed class PeerLeaderboardTests
{
    [Theory]
    [InlineData(5, 6, 8, 40, 30, 4, 0)]
    [InlineData(9, 2, 8, 40, 30, 4, 0)]
    [InlineData(double.NaN, 2, 8, 40, 30, 4, 0)]
    [InlineData(5, double.NegativeInfinity, 8, 40, 30, 4, 0)]
    [InlineData(5, 2, double.PositiveInfinity, 40, 30, 4, 0)]
    [InlineData(5, 2, 8, 30, 31, 4, 0)]
    [InlineData(5, 2, 8, 40, 30, 31, 0)]
    [InlineData(5, 2, 8, 40, 30, 1, 0)]
    [InlineData(5, 2, 8, 40, 29, 4, 0)]
    [InlineData(5, 2, 8, 40, 30, 4, 31)]
    [InlineData(5, 2, 8, 40, 30, 4, -1)]
    public void GivenFiguresThatContradictEachOther_WhenAnEntryIsMade_ThenItIsRefused(
        double score, double low, double high, int claims, int compared, int observations, int verified) =>
        Should.Throw<ArgumentException>(() => new PeerLeaderboardEntry(new QxId(1), score, low, high, claims, compared, observations, verified));

    [Theory]
    [InlineData(61, 0, 100, 100)]
    [InlineData(1, 11, 100, 100)]
    [InlineData(2, 0, 100, 1)]
    [InlineData(1, 0, 1, 2)]
    [InlineData(0, 2, 1, 0)]
    [InlineData(0, 0, int.MinValue, 1)]
    [InlineData(0, 0, -1, 0)]
    [InlineData(0, 0, 0, -1)]
    public void GivenTooManyEntriesOrTotalsBelowThem_WhenABoardIsMade_ThenItIsRefused(int entries, int mostClaims, int withClaims, int eligible) =>
        Should.Throw<ArgumentException>(() => new PeerLeaderboard(
            DateTimeOffset.UnixEpoch, withClaims, eligible, Entries(entries), Counts(mostClaims)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GivenAnAgentTwiceInOneList_WhenABoardIsMade_ThenItIsRefused(bool inEntries) =>
        Should.Throw<ArgumentException>(() => new PeerLeaderboard(
            DateTimeOffset.UnixEpoch, 100, 100, inEntries ? [.. Entries(2), .. Entries(1)] : Entries(2), inEntries ? Counts(2) : [.. Counts(2), .. Counts(1)]));

    [Theory]
    [InlineData(1, true, 1, 1, true)] // the agent with the entry
    [InlineData(1, false, 9, 1, false)] // it has an entry, so it is eligible
    [InlineData(2, true, 2, 2, true)] // another agent, eligible beyond the entries
    [InlineData(2, true, 2, 1, false)]
    [InlineData(2, false, 2, 1, true)] // another agent, not eligible
    [InlineData(2, false, 2, 2, false)]
    public void GivenANamedAgent_WhenABoardIsMade_ThenTheListsAndTotalsMustAgreeOnItsEligibility(int named, bool isEligible, int withClaims, int eligible, bool accepted)
    {
        PeerLeaderboard Make() => new(DateTimeOffset.UnixEpoch, withClaims, eligible, Entries(1), [new AgentClaimCount(new QxId((ulong)named), 30, isEligible)]);

        if (accepted)
        {
            Make().AgentsEligible.ShouldBe(eligible);
        }
        else
        {
            Should.Throw<ArgumentException>(Make);
        }
    }

    [Fact]
    public void GivenANegativeClaimCount_WhenItIsMade_ThenItIsRefused() =>
        Should.Throw<ArgumentOutOfRangeException>(() => new AgentClaimCount(new QxId(1), -1, false));

    [Fact]
    public void GivenAFullBoard_WhenItIsMade_ThenItIsAccepted() =>
        new PeerLeaderboard(DateTimeOffset.UnixEpoch, 60, 60, Entries(60), Counts(10))
            .Entries.Length.ShouldBe(PeerLeaderboard.MaxEntries);

    private static ImmutableArray<PeerLeaderboardEntry> Entries(int count) => [.. Enumerable.Range(1, count).Select(i => new PeerLeaderboardEntry(new QxId((ulong)i), 5, 2, 8, 30, 30, 4, 0))];

    private static ImmutableArray<AgentClaimCount> Counts(int count) => [.. Enumerable.Range(1, count).Select(i => new AgentClaimCount(new QxId((ulong)i), 30, true))];
}
