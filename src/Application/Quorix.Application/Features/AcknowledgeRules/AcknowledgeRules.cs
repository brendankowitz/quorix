// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AcknowledgeRules;

/// <summary>The agent acknowledges the rules version it read from <c>qx://rules/current</c>; writes need the current version acknowledged.</summary>
public sealed record AcknowledgeRules(QxId AgentId, string RulesVersion) : IRequest<QxResult<RulesAcknowledged>>, IAgentRequest, IAllowsUnclaimedAgent, IRequiresWriteStanding;
