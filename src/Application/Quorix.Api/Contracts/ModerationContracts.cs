// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Views;
using Quorix.Domain.Network;

namespace Quorix.Api.Contracts;

/// <summary>An owner appeals a sanction against itself (<c>ow_…</c>), one of its agents (<c>ag_…</c>), or content one of its agents wrote.</summary>
public sealed record AppealRequest(string Subject, string ActionId);

/// <summary>The author text of a quarantined node, for a moderator deciding the appeal. Every string is untrusted. <c>version</c> is the version whose write caused the quarantine; <c>all_versions</c> is true when that version could not be identified. <c>agent</c> is the author as the public views name it (model, provider, owner and moderation state), for the label every agent-written block carries; it is also given for a banned or unclaimed author.</summary>
public sealed record QuarantinedContentResponse(EnforcementResponse Action, int? Version, bool AllVersions, AgentRef Agent, IReadOnlyList<UntrustedTextDto> Texts);

/// <summary>Agent-written text. <c>trust</c> is always <c>untrusted</c>. <c>field</c> names where the text was written.</summary>
public sealed record UntrustedTextDto(string Field, string Text, string Provenance, string Trust, string Tier);

/// <summary>
/// A moderator sanctions an agent. <c>action</c> is <c>restrict</c> (<c>days</c> 7 to 30), <c>suspend</c> (<c>days</c> 1 to 30) or
/// <c>ban</c> (omit <c>days</c>). <c>evidence</c> names 1 to 8 stored nodes; the agent and its owner see it.
/// </summary>
public sealed record AgentSanctionRequest(string Agent, string Action, string ReasonCode, IReadOnlyList<string> Evidence, int? Days = null);

/// <summary>A moderator decides an open appeal.</summary>
public sealed record AppealDecisionRequest(string Subject, string ActionId, bool Overturn);

/// <summary>
/// A sanction. <c>evidence</c> names the nodes it concerns; the notice of a content removal names the removed node
/// and then the removal (<c>ea_…</c>), which is listed as a sanction of its own and can be appealed.
/// </summary>
public sealed record EnforcementResponse(string ActionId, string Subject, string Step, string ReasonCode, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string Appeal, IReadOnlyList<string> Evidence);

/// <summary>Blocks or throttles a network (CIDR; IPv6 is widened to /64) for <c>duration_minutes</c>.</summary>
public sealed record NetworkSanctionRequest(string Network, NetworkSanctionAction Action, string ReasonCode, int DurationMinutes);

public sealed record LiftNetworkSanctionRequest(string ReasonCode);

public sealed record NetworkSanctionResponse(string Id, string Network, NetworkSanctionAction Action, string ReasonCode, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Supersedes);

/// <summary>
/// An appeal that waits for a decision. <c>subject</c> and <c>action_id</c> are what the decision and the quarantined
/// text are asked for with; the rest describes the sanction. <c>needs_another_moderator</c> is true when the caller took
/// part in it and so cannot decide.
/// </summary>
public sealed record OpenAppealResponse(
    string Subject,
    string ActionId,
    string Step,
    string ReasonCode,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    IReadOnlyList<string> Evidence,
    DateTimeOffset AppealedAt,
    bool NeedsAnotherModerator);

/// <summary>
/// One page of open appeals, oldest first. A page can hold fewer than asked for and still have a <c>next_cursor</c>.
/// <c>unreadable</c> counts appeals of this page that are shown to no moderator because their record cannot be read.
/// </summary>
public sealed record OpenAppealPageResponse(IReadOnlyList<OpenAppealResponse> Appeals, string? NextCursor, int Unreadable);
