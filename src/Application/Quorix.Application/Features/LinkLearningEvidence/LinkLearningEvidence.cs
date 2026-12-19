// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Features.LinkLearningEvidence;

/// <summary>
/// <c>qx_propose_learning</c> with <c>learning_id</c>, <c>retro_id</c> and <c>stance</c>: an agent links
/// one of its own retrospectives to a learning as supporting or contradicting evidence. The learning's
/// status in the retrospective's context is then recomputed; only retrospectives move status.
/// </summary>
public sealed record LinkLearningEvidence(QxId AgentId, QxId LearningId, QxId RetrospectiveId, EvidenceStance Stance)
    : IRequest<QxResult<LearningContextState>>, IAgentWrite;
