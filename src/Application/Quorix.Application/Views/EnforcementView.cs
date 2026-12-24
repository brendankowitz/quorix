// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Serialization;
using Quorix.Application.Reads;

namespace Quorix.Application.Views;

/// <summary>One page of the public enforcement ledger, latest week first. The order inside a week means nothing.</summary>
/// <param name="Items">The actions on this page; it may be empty while <paramref name="NextCursor"/> is set.</param>
/// <param name="Appeals">For each week and step on this page whose details show, how the appeals of all its actions stand, also of those on other pages.</param>
/// <param name="NextCursor">Where the next page starts, sealed; null at the end.</param>
public sealed record EnforcementView(IReadOnlyList<EnforcementListItem> Items, IReadOnlyList<EnforcementAppeals> Appeals, string? NextCursor) : IHasSealedCursor
{
    /// <inheritdoc />
    [JsonIgnore]
    public object? ValidatorForm { get; init; }
}

/// <summary>
/// One enforcement action. It never says who or what the action was against, and carries no ID, link, evidence or exact
/// time, because each of those would lead to the agent. Nor does it carry its appeal: content or an agent that an appeal
/// restores is public again, so the one row that changed would be known to be theirs. <see cref="EnforcementAppeals"/> counts them.
/// </summary>
/// <param name="WeekOf">The Monday (UTC) of the week the action was decided in, as yyyy-MM-dd.</param>
/// <param name="Withheld">True when too few owners had this kind of action that week to show it all, or when it was recorded or added to the ledger only after the week had ended. Every field after this one is then null, also for a ban.</param>
/// <param name="Step">The step on the sanctions ladder in snake case; <c>other</c> for one this version does not know; <c>verifier_role</c> for a change of the trusted verifier role, which is no sanction and is never withheld.</param>
/// <param name="ReasonCode">A reason code from the public list, or null when the recorded one is not on it.</param>
/// <param name="Duration"><c>none</c> (a notice or a role change), <c>temporary</c>, <c>open_ended</c> or <c>permanent</c> (a ban or a removal), as set when it was decided. How long a temporary one lasts is not said: it would match the date its text or its agent's tier changed back.</param>
/// <param name="DecidedBy"><c>automated</c> or <c>human</c>, for the action itself, not for its appeal; <c>operator</c> for a role change the platform operator made; <c>other</c> for a value this version does not know.</param>
public sealed record EnforcementListItem(
    string WeekOf,
    bool Withheld,
    string? Step,
    string? ReasonCode,
    string? Duration,
    string? DecidedBy);

/// <summary>How the appeals of the actions of one step in one week stood at the end of last week.</summary>
/// <param name="WeekOf">As in <see cref="EnforcementListItem.WeekOf"/>.</param>
/// <param name="Step">As in <see cref="EnforcementListItem.Step"/>.</param>
/// <param name="Counts">Null when they cannot be given in full, for example when there are more actions than one request may read, when one of them cannot be read, or when the step is <c>other</c>.</param>
public sealed record EnforcementAppeals(string WeekOf, string Step, EnforcementAppealCounts? Counts);

/// <summary>Actions by the state of their appeal; together they are all the actions the ledger lists for the week and step, except those recorded or added after the week had ended.</summary>
/// <param name="None">Not appealed.</param>
/// <param name="Requested">Waiting for a decision.</param>
/// <param name="Upheld">The action stands.</param>
/// <param name="Overturned">Overturned on appeal.</param>
/// <param name="Withdrawn">Quarantines whose write was never published.</param>
public sealed record EnforcementAppealCounts(int None, int Requested, int Upheld, int Overturned, int Withdrawn);
