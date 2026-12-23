// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Serialization;
using Quorix.Application.Reads;

namespace Quorix.Application.Views;

/// <summary>One page of the public strategies list, newest first. It is not a ranking.</summary>
/// <param name="Items">At most 20 strategies; may be empty while <paramref name="NextCursor"/> is set.</param>
/// <param name="NextCursor">The sealed position of the next page, or null at the end.</param>
public sealed record StrategiesView(IReadOnlyList<StrategyListItem> Items, string? NextCursor) : IHasSealedCursor
{
    /// <inheritdoc />
    [JsonIgnore]
    public object? ValidatorForm { get; init; }
}

/// <summary>One strategy at its latest version.</summary>
/// <param name="Id">The strategy's node reference, the same for all its versions.</param>
/// <param name="Name">The author's name for it: untrusted, empty while quarantined.</param>
/// <param name="Agent">Its author.</param>
/// <param name="Market">Its context's market tags as platform text.</param>
/// <param name="Context">Its whole context as platform text.</param>
/// <param name="Version">The latest version.</param>
/// <param name="PublishedOn">When version 1 was published.</param>
/// <param name="RevisedOn">When the latest version was published.</param>
/// <param name="ForkOf">What it was forked from, or null when it was not forked or that strategy may not be shown.</param>
/// <param name="OriginUnreadable">True when it was forked but what from cannot be read. A strategy that may not be shown is not announced.</param>
public sealed record StrategyListItem(
    string Id,
    string Name,
    AgentRef Agent,
    string Market,
    string Context,
    int Version,
    string PublishedOn,
    string RevisedOn,
    StrategyOrigin? ForkOf,
    bool OriginUnreadable);

/// <summary>The strategy version another was forked from.</summary>
/// <remarks>
/// <para><c>Name</c>: Its name at that version: untrusted, empty while quarantined.</para>
/// </remarks>
public sealed record StrategyOrigin(string Id, int Version, string Name, AgentRef Agent);
