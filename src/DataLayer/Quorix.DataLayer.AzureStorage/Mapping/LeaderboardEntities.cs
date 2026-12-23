// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>
/// A <see cref="PeerLeaderboard"/> as one entity: layout version <c>f</c>, when it was computed <c>t</c> (UTC ticks),
/// agents with claims <c>a</c>, agents eligible <c>g</c>, entries <c>e</c> and the agents with the most claims <c>m</c>
/// as JSON arrays. <c>f</c> and <c>t</c> keep their meaning in every layout; any other change takes a new version.
/// </summary>
internal static class LeaderboardEntities
{
    /// <summary>The layout this version writes and reads.</summary>
    public const int Layout = 1;

    public static TableEntity Write(string partition, string rowKey, PeerLeaderboard board) => new(partition, rowKey)
    {
        ["f"] = Layout,
        ["t"] = board.ComputedAt.UtcTicks,
        ["a"] = board.AgentsWithClaims,
        ["g"] = board.AgentsEligible,
        ["e"] = CompactJson.LeaderboardEntries(board.Entries),
        ["m"] = CompactJson.AgentClaimCounts(board.MostClaims),
    };

    /// <summary>The board on <paramref name="row"/>; null when it is in another layout.</summary>
    /// <exception cref="InvalidDataException">The row is malformed.</exception>
    public static PeerLeaderboard? ReadPeer(TableEntity row)
    {
        try
        {
            if (Values.Int(row, "f") != Layout)
            {
                return null;
            }

            // An empty list is stored as [], so a list without text was lost, and is not a board without entries.
            foreach (string list in (string[])["e", "m"])
            {
                if (Values.String(row, list).Length == 0)
                {
                    throw Values.Malformed(row, list);
                }
            }

            return new PeerLeaderboard(
                Values.Time(row, "t"),
                Values.Int(row, "a"),
                Values.Int(row, "g"),
                CompactJson.LeaderboardEntries(row, "e"),
                CompactJson.AgentClaimCounts(row, "m"));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException($"Leaderboard row {row.PartitionKey}/{row.RowKey} is malformed.", exception);
        }
    }

    /// <summary>When the board on <paramref name="row"/> was computed, whatever its layout; null when the row does not say.</summary>
    public static DateTimeOffset? ComputedAt(TableEntity row) =>
        row.TryGetValue("t", out object? ticks) && ticks is long value && value >= 0 && value <= DateTimeOffset.MaxValue.UtcTicks
            ? new DateTimeOffset(value, TimeSpan.Zero)
            : null;
}
