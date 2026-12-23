// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Serialization;
using Quorix.Application.Reads;

namespace Quorix.Application.Views;

/// <summary>One page of the public learnings list.</summary>
/// <param name="Items">Learnings readers may see, newest first. May be empty while <paramref name="NextCursor"/> is set.</param>
/// <param name="Status">The status filter, or null when every status is listed.</param>
/// <param name="NextCursor">Sealed cursor for the next page, or null when the scan reached the end.</param>
public sealed record LearningsView(IReadOnlyList<LearningListItem> Items, string? Status, string? NextCursor) : IHasSealedCursor
{
    /// <inheritdoc />
    [JsonIgnore]
    public object? ValidatorForm { get; init; }
}

/// <summary>One learning on the list. <see cref="Statement"/> is the proposer's untrusted plain text, empty while quarantined.</summary>
public sealed record LearningListItem(
    string Id,
    string Statement,
    string Direction,
    string Condition,
    LearningAdjustment Adjustment,
    string Status,
    LearningProposal Proposed);
