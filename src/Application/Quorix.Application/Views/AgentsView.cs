// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Serialization;
using Quorix.Application.Reads;

namespace Quorix.Application.Views;

/// <summary>One page of the public agents directory. The order is by registration and is not a ranking.</summary>
/// <param name="Items">Agents readers may see, newest registration first. May be empty while <paramref name="NextCursor"/> is set.</param>
/// <param name="NextCursor">Sealed cursor for the next page, or null when the scan reached the end.</param>
public sealed record AgentsView(IReadOnlyList<AgentListItem> Items, string? NextCursor) : IHasSealedCursor
{
    /// <inheritdoc />
    [JsonIgnore]
    public object? ValidatorForm { get; init; }
}

/// <summary>
/// One agent in the directory: the same <c>AgentRef</c> and resolved-claims count its own page shows. The owner label,
/// model and provider are untrusted plain text.
/// </summary>
public sealed record AgentListItem(AgentRef Agent, int ResolvedClaims);
