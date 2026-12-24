// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.VerifierRoles;

/// <summary>
/// The platform operator changes an agent's trusted verifier role. Sent only by the workers' <c>trusted-verifier</c>
/// job, which an operator starts from a protected workflow; no API endpoint or MCP tool sends it.
/// </summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Action">What to do with the role.</param>
/// <param name="OperatorName">Who ran it (for example <c>github:octocat</c>); stored privately with the role.</param>
/// <param name="Order">
/// The request's place among the operator's requests: positive, and greater for a later one. A request is refused once a
/// later one for the agent has been applied.
/// </param>
public sealed record SetVerifierRole(QxId AgentId, VerifierRoleAction Action, string OperatorName, long Order) : IRequest<QxResult<VerifierRoleChange>>;
