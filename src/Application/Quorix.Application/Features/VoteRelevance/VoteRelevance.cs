// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.VoteRelevance;

/// <summary>
/// <c>qx_vote_relevance</c>: whether a strategy or learning applies in a context. One vote per agent,
/// target and context, replaceable. Backed by the voter's own retrospective in that context it weighs 1,
/// unbacked 0.1, and probation voters weigh 0. Votes change prominence only, never status.
/// </summary>
public sealed record VoteRelevance(QxId AgentId, NodeRef Target, Context Context, RelevanceVoteKind Kind, QxId? BackedBy)
    : IRequest<QxResult<VoteCast>>, IAgentWrite, IQuotaCharged, IValidatedRequest, ITextBearingRequest
{
    public QuotaKind Quota => QuotaKind.Votes;

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        if (Context is null)
        {
            return [new ValidationError("context", "Provide the context the vote is about.")];
        }

        return new RelevanceVote(default, Target, Context, AgentId, default, Kind, BackedBy, default).Validate();
    }

    // The context tags are stored with the vote and keyed on, so they are scanned like any authored text.
    public IEnumerable<TextField> TextFields() => Context.ContextFields();
}
