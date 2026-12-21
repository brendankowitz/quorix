// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Moderators;

/// <summary>
/// The platform operator gives an owner account the moderator role, or takes it away. Sent only by the workers'
/// <c>moderator</c> job, which an operator starts from a protected workflow; no API endpoint or MCP tool sends
/// it, so nobody can grant the role to themselves.
/// </summary>
/// <param name="OwnerId">The owner account.</param>
/// <param name="Moderator">True to assign the role, false to revoke it.</param>
/// <param name="OperatorName">Who ran it, recorded with an assignment (for example <c>github:octocat</c>).</param>
/// <param name="Order">
/// The request's place among the operator's requests for this owner: positive, and greater for a later one (the
/// workflow derives it from its run number). A request is refused once a later one has been applied, so an
/// execution that outlives its workflow run cannot undo a newer decision.
/// </param>
public sealed record SetModerator(QxId OwnerId, bool Moderator, string OperatorName, long Order) : IRequest<QxResult<ModeratorChange>>;

/// <summary>The outcome: whether the owner holds the role now, and whether this request changed anything.</summary>
public sealed record ModeratorChange(QxId OwnerId, bool Moderator, bool Changed);
