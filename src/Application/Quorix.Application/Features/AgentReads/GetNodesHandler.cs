// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AgentReads;

/// <summary>Hidden and absent nodes are reported alike, in <c>not_found</c>, by their canonical reference.</summary>
public sealed class GetNodesHandler(AgentNodes nodes, CursorProtector cursors) : IRequestHandler<GetNodes, QxResult<GetNodesResult>>
{
    public async Task<QxResult<GetNodesResult>> HandleAsync(GetNodes request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Validate(default) is { } invalid)
        {
            return QxResult.Failure<GetNodesResult>(invalid);
        }

        List<NodeRef> refs = [.. request.Ids.Select(NodeRef.Parse).Distinct()];

        string? token = null;
        if (request.ReportsCursor is { } sent)
        {
            switch (SearchCursor.TryOpen(cursors, sent, request.AgentId, ReportsOf(refs[0]), out SearchCursor opened))
            {
                case CursorOpening.Malformed:
                    return QxResult.Failure<GetNodesResult>(GetNodes.InvalidCursor);
                case CursorOpening.NotAuthentic:
                    return QxResult.Failure<GetNodesResult>(GetNodes.ExpiredCursor);
            }

            token = opened.PageToken;
        }

        List<AgentNode> found = [];
        List<string> missing = [];
        ReportBudget reports = new(request.MaxReports);
        int claimsLeft = refs.Count(r => r.Type == NodeType.Claim);
        string? next = null;
        foreach (NodeRef node in refs)
        {
            AgentNode? shown;
            if (node.Type != NodeType.Claim)
            {
                shown = await nodes.GetByIdAsync(node, cancellationToken);
            }
            else
            {
                QxResult<ClaimNode> claim;
                try
                {
                    claim = await nodes.GetClaimAsync(node.Id, request.AgentId, reports, claimsLeft--, token, cancellationToken);
                }
                catch (ArgumentException) when (token is not null)
                {
                    // The cursor opened, so this server sealed it: its token is of a form the store no longer reads.
                    return QxResult.Failure<GetNodesResult>(GetNodes.ExpiredCursor);
                }

                if (claim.Error is { } error && error.Code != QxErrorCodes.NotFound)
                {
                    // The lookup did not finish, so the claim is not reported as missing.
                    return QxResult.Failure<GetNodesResult>(error);
                }

                (shown, next) = claim.IsSuccess ? (claim.Value.Node, claim.Value.NextReportsToken) : (null, null);
            }

            if (shown is not null)
            {
                found.Add(shown);
            }
            else
            {
                missing.Add(node.ToString());
            }
        }

        // A cursor continues one claim's reports, so only a claim asked for alone gets one.
        if (next is null || refs.Count > 1)
        {
            return QxResult.Success(new GetNodesResult(found, missing));
        }

        SearchCursor position = new(next, null);
        return QxResult.Success(new GetNodesResult(found, missing, position.Seal(cursors, request.AgentId, ReportsOf(refs[0])))
        {
            CursorValidator = position.Validator(cursors, request.AgentId, ReportsOf(refs[0])),
        });
    }

    // What the cursor is bound to besides the caller; a search's hash is hexadecimal, so neither opens as the other.
    private static string ReportsOf(NodeRef claim) => $"reports|{claim}";
}
