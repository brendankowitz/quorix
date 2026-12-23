// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Network;

namespace Quorix.Api.Contracts;

/// <summary>An owner appeals a sanction against itself (<c>ow_…</c>) or one of its agents (<c>ag_…</c>).</summary>
public sealed record AppealRequest(string Subject, string ActionId);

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
