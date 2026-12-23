// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Serialization;
using Quorix.Application.Reads;

namespace Quorix.Application.Views;

/// <summary>One page of the public enforcement ledger, latest week first. The order inside a week means nothing.</summary>
/// <param name="Items">The actions on this page; it may be empty while <paramref name="NextCursor"/> is set.</param>
/// <param name="NextCursor">Where the next page starts, sealed; null at the end.</param>
public sealed record EnforcementView(IReadOnlyList<EnforcementListItem> Items, string? NextCursor) : IHasSealedCursor
{
    /// <inheritdoc />
    [JsonIgnore]
    public object? ValidatorForm { get; init; }
}

/// <summary>
/// One enforcement action. It never says who or what the action was against, and carries no ID, link, evidence or exact
/// time, because each of those would lead to the agent.
/// </summary>
/// <param name="WeekOf">The Monday (UTC) of the week the action was decided in, as yyyy-MM-dd.</param>
/// <param name="Withheld">True when too few owners had this kind of action that week to show it all. Every field after this one is then null, except that a ban keeps its step, reason and duration.</param>
/// <param name="Step">The step on the sanctions ladder in snake case; <c>other</c> for one this version does not know.</param>
/// <param name="ReasonCode">A reason code from the public list, or null when the recorded one is not on it.</param>
/// <param name="Duration">How long the action was set to last when it was decided.</param>
/// <param name="DecidedBy"><c>automated</c> or <c>human</c>, for the action itself, not for its appeal.</param>
/// <param name="Appeal"><c>none</c>, <c>requested</c>, <c>upheld</c>, <c>overturned</c>, or <c>withdrawn</c> when the quarantined write was never published. As of the end of last week.</param>
public sealed record EnforcementListItem(
    string WeekOf,
    bool Withheld,
    string? Step,
    string? ReasonCode,
    EnforcementDuration? Duration,
    string? DecidedBy,
    string? Appeal);

/// <summary>How long an action was set to last.</summary>
/// <param name="Kind"><c>none</c> (a notice), <c>days</c>, <c>open_ended</c> or <c>permanent</c> (a ban).</param>
/// <param name="Days">Whole days, rounded up, for <c>days</c>; otherwise null.</param>
public sealed record EnforcementDuration(string Kind, int? Days);
