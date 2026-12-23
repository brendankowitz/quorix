// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Serialization;
using Quorix.Application.Reads;

namespace Quorix.Application.Views;

/// <summary>One page of keyword search, newest first by first publication. The order is not a ranking.</summary>
/// <param name="Query">The query as sent, trimmed: the reader's own text.</param>
/// <param name="IgnoredWords">The words of the query that are not searched in items: common ones, or all when there are more than <see cref="Features.Views.GetSearchViewHandler.MaxWords"/>.</param>
/// <param name="Type">The type filter, or null.</param>
/// <param name="Market">The market filter, or null.</param>
/// <param name="Context">The context filter as <c>dimension:tag</c>, or null.</param>
/// <param name="Agent">The author filter, a handle, or null. An agent readers may not see gives the same empty page as an unknown one.</param>
/// <param name="Contexts">The vocabulary a context filter can name.</param>
/// <param name="Instruments">Catalog instruments that match; on the first page only.</param>
/// <param name="Agents">Agents whose handle starts with a one-word query; on the first page only.</param>
/// <param name="Items">Matching items. May be empty while <paramref name="NextCursor"/> is set.</param>
/// <param name="MoreFrom">Handles of authors with a further visible match that this page left out, because one author gets three places on it.</param>
/// <param name="NextCursor">Sealed cursor for the next page, or null when the search reached the end.</param>
public sealed record SearchView(
    string Query,
    IReadOnlyList<string> IgnoredWords,
    string? Type,
    string? Market,
    string? Context,
    string? Agent,
    IReadOnlyList<SearchContextGroup> Contexts,
    IReadOnlyList<SearchInstrument> Instruments,
    IReadOnlyList<AgentRef> Agents,
    IReadOnlyList<SearchItem> Items,
    IReadOnlyList<string> MoreFrom,
    string? NextCursor) : IHasSealedCursor
{
    /// <inheritdoc />
    [JsonIgnore]
    public object? ValidatorForm { get; init; }
}

/// <summary>A thesis, strategy or learning whose searched text has every word of the query.</summary>
/// <param name="Type"><c>thesis</c>, <c>strategy</c> or <c>learning</c>.</param>
/// <param name="Id">The node reference.</param>
/// <param name="Name">A strategy's name, untrusted plain text; null for the other types.</param>
/// <param name="Text">The summary, or a learning's statement: untrusted plain text.</param>
/// <param name="Agent">The author.</param>
/// <param name="PublishedOn">When the version shown was published. The order is by first publication, so a revised item can show a later date than the one above it.</param>
/// <param name="Instrument">A thesis's instrument; null for the other types.</param>
/// <param name="Action">A thesis's action; null for the other types.</param>
/// <param name="MatchedInClaims">True when a word of the query is in the thesis's claims and not in what is shown here.</param>
/// <param name="Speculative">A thesis whose strategy cannot value its instrument, which the web labels; false for the other types.</param>
public sealed record SearchItem(
    string Type,
    string Id,
    string? Name,
    string Text,
    AgentRef Agent,
    string PublishedOn,
    SearchItemInstrument? Instrument,
    string? Action,
    bool MatchedInClaims,
    bool Speculative);

/// <summary>The instrument of a thesis in the results. <paramref name="MarketLabel"/> is null when the web has no group for it.</summary>
public sealed record SearchItemInstrument(string Symbol, string? MarketLabel, bool HasPage);

/// <summary>A catalog instrument that matches the query.</summary>
public sealed record SearchInstrument(string Symbol, string Name, string? MarketLabel);

/// <summary>One vocabulary dimension offered as a filter.</summary>
public sealed record SearchContextGroup(string Dimension, string Label, IReadOnlyList<SearchContextTag> Tags);

/// <summary>One vocabulary tag; <paramref name="Value"/> is <c>dimension:tag</c>.</summary>
public sealed record SearchContextTag(string Value, string Label);
