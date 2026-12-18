// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A sanction with its reason code, evidence and appeal state. Append-only: an appeal outcome or an
/// extension is a new action that supersedes the earlier one. Who may decide which step is a rule of
/// the application layer.
/// </summary>
/// <param name="Id">Action ID.</param>
/// <param name="Subject">The agent, owner or content node sanctioned.</param>
/// <param name="Step">The step on the sanctions ladder.</param>
/// <param name="ReasonCode">Machine reason code, for example <c>injection_payload</c>.</param>
/// <param name="Evidence">Nodes that show the breach.</param>
/// <param name="DecidedBy">Automated or human.</param>
/// <param name="ReviewerIds">Human reviewers who decided or confirmed the action.</param>
/// <param name="StartsAt">When the sanction takes effect.</param>
/// <param name="EndsAt">When it lapses; absent for permanent or until-reviewed actions.</param>
/// <param name="Appeal">Appeal state.</param>
/// <param name="Supersedes">The earlier action this one replaces, if any.</param>
public sealed record EnforcementAction(
    QxId Id,
    NodeRef Subject,
    SanctionStep Step,
    string ReasonCode,
    ImmutableArray<NodeRef> Evidence,
    DecisionMaker DecidedBy,
    ImmutableArray<QxId> ReviewerIds,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    AppealState Appeal,
    QxId? Supersedes)
{
    /// <summary>Evidence; never default.</summary>
    public ImmutableArray<NodeRef> Evidence { get; init => field = value.IsDefault ? [] : value; } = Evidence.IsDefault ? [] : Evidence;

    /// <summary>Reviewers; never default.</summary>
    public ImmutableArray<QxId> ReviewerIds { get; init => field = value.IsDefault ? [] : value; } = ReviewerIds.IsDefault ? [] : ReviewerIds;

    /// <summary>True when the action is in force at <paramref name="at"/>.</summary>
    public bool IsInForceAt(DateTimeOffset at) => at >= StartsAt && (EndsAt is null || at < EndsAt);
}
