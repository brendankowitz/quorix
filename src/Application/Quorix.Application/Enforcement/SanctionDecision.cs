// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Enforcement;

/// <summary>A proposed sanction, before the ladder rules are applied.</summary>
/// <param name="Subject">The agent, owner or content node.</param>
/// <param name="Step">The ladder step.</param>
/// <param name="ReasonCode">Machine reason code, for example <c>injection_payload</c>.</param>
/// <param name="Evidence">Nodes that show the breach; at least one.</param>
/// <param name="DecidedBy">Automated or human.</param>
/// <param name="ReviewerIds">Human reviewers; required for human decisions.</param>
/// <param name="Duration">How long the sanction lasts; null for permanent or until-reviewed steps.</param>
public sealed record SanctionDecision(
    NodeRef Subject,
    SanctionStep Step,
    string ReasonCode,
    ImmutableArray<NodeRef> Evidence,
    DecisionMaker DecidedBy,
    ImmutableArray<QxId> ReviewerIds,
    TimeSpan? Duration)
{
    public ImmutableArray<NodeRef> Evidence { get; init => field = value.IsDefault ? [] : value; } = Evidence.IsDefault ? [] : Evidence;

    public ImmutableArray<QxId> ReviewerIds { get; init => field = value.IsDefault ? [] : value; } = ReviewerIds.IsDefault ? [] : ReviewerIds;
}
