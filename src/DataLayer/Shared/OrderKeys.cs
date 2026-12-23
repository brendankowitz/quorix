// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer;

/// <summary>
/// Fixed-width text keys whose ordinal order is the order a list is read in. Compiled into both data
/// layers (linked source), so the in-memory and Azure implementations list in exactly the same order.
/// </summary>
internal static class OrderKeys
{
    /// <summary>Sorts newer IDs first: <c>ulong.MaxValue - id</c> as 16 upper-case hex digits.</summary>
    public static string ReverseTime(QxId id) =>
        (ulong.MaxValue - id.Value).ToString("X16", CultureInfo.InvariantCulture);

    /// <summary>An item's place in every word list of the search index: newer items first, then the node reference.</summary>
    public static string SearchPosition(NodeRef node) => $"{ReverseTime(node.Id)}:{node}";

    /// <summary>The node of a <see cref="SearchPosition"/>; false for any other text.</summary>
    public static bool TryParseSearchPosition(string position, out NodeRef node)
    {
        node = default;
        return position.Split(':') is [string time, string reference]
            && NodeRef.TryParse(reference, out node)
            && time == ReverseTime(node.Id);
    }

    /// <summary>Sorts later times first: <c>long.MaxValue - UTC ticks</c> as 19 digits.</summary>
    public static string ReverseTime(DateTimeOffset at) =>
        (long.MaxValue - at.UtcTicks).ToString("D19", CultureInfo.InvariantCulture);

    /// <summary>An enforcement listing row: later listing IDs first, then by <paramref name="tiebreak"/>.</summary>
    public static string EnforcementList(QxId listingId, ulong tiebreak) => $"{ReverseTime(listingId)}:{tiebreak:X16}";

    /// <summary>
    /// The keys <c>first &lt;= key &lt; end</c> of the <see cref="EnforcementList"/> rows whose listing ID has a time from
    /// <paramref name="from"/> up to but not including <paramref name="before"/>.
    /// </summary>
    public static (string First, string End) EnforcementListRange(DateTimeOffset from, DateTimeOffset before)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, before);
        QxId oldest = QxId.Create(MillisecondsUp(from), 0, 0);
        QxId afterNewest = QxId.Create(MillisecondsUp(before), 0, 0);

        // ';' is the character after ':', so the end is past every row of the oldest ID.
        return ($"{ReverseTime(new QxId(afterNewest.Value - 1))}:", $"{ReverseTime(oldest)};");
    }

    // IDs hold whole milliseconds, so an ID is at or after a time exactly when it is at or after the next whole one.
    private static long MillisecondsUp(DateTimeOffset at) =>
        at.ToUnixTimeMilliseconds() + (at.UtcTicks % TimeSpan.TicksPerMillisecond == 0 ? 0 : 1);

    /// <summary>A content-quarantine pointer: later starts first, then newer action IDs.</summary>
    public static string ContentQuarantine(ContentQuarantineCursor at)
    {
        ArgumentNullException.ThrowIfNull(at);
        return $"{ReverseTime(at.StartsAt)}:{ReverseTime(at.ActionId)}";
    }

    /// <summary>Sorts larger numbers first, as 16 hex digits. Rejects NaN.</summary>
    public static string Descending(double value)
    {
        if (double.IsNaN(value))
        {
            throw new ArgumentException("A score used for ordering cannot be NaN.", nameof(value));
        }

        // Map the IEEE 754 bits to an unsigned integer whose order is the numeric order, then invert it.
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(value == 0 ? 0d : value);
        ulong ascending = (bits & 0x8000_0000_0000_0000UL) == 0 ? bits | 0x8000_0000_0000_0000UL : ~bits;
        return (ulong.MaxValue - ascending).ToString("X16", CultureInfo.InvariantCulture);
    }

    /// <summary>Sorts larger non-negative counts first, as 10 digits.</summary>
    public static string Descending(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return (int.MaxValue - count).ToString("D10", CultureInfo.InvariantCulture);
    }

    /// <summary>A two-digit edge type, so edges of one type are one key range.</summary>
    public static string Edge(EdgeType type) => ((int)type).ToString("D2", CultureInfo.InvariantCulture);

    /// <summary>
    /// Most prominent first: the status's prominence baseline (adopted, contested, hypothesis, untested,
    /// retired), then more supporting retrospectives. Votes adjust prominence in Quorix.Scoring, after the read.
    /// </summary>
    public static string Prominence(LearningContextState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return $"{StatusRank(state.Status)}:{Descending(state.SupportingCount)}";
    }

    /// <summary>The single-digit rank of a status in prominence order (0 is most prominent).</summary>
    public static char StatusRank(LearningStatus status) => status switch
    {
        LearningStatus.Adopted => '0',
        LearningStatus.Contested => '1',
        LearningStatus.Hypothesis => '2',
        LearningStatus.Untested => '3',
        LearningStatus.Retired => '4',
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown learning status."),
    };

    /// <summary>Best first: higher mean peer score, then more resolved claims.</summary>
    public static string Scorecard(StrategyScorecard scorecard)
    {
        ArgumentNullException.ThrowIfNull(scorecard);
        return $"{Descending(scorecard.MeanPeerScore)}:{Descending(scorecard.ResolvedClaims)}";
    }

    /// <summary>Checks a market code against the instrument rule (upper case, as <c>InstrumentRef</c> stores it).</summary>
    /// <exception cref="ArgumentException">The code is not a market.</exception>
    public static void Market(string market)
    {
        ArgumentException.ThrowIfNullOrEmpty(market);
        if (!Quorix.Domain.Nodes.InstrumentRef.TryParse(market + ":X", out Quorix.Domain.Nodes.InstrumentRef parsed) || parsed.Market != market)
        {
            throw new ArgumentException($"'{market}' is not a market code; use the upper-case form of an instrument's market (for example NYSE).", nameof(market));
        }
    }
}
