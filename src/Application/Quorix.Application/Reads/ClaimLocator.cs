// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>Finds a claim by its ID alone, through the edge from the thesis that asserts it. Four reads and the author's, or a few more where the edge list has empty pages.</summary>
public sealed class ClaimLocator(IEdgeStore edges, IThesisStore theses, ReadVisibility visibility)
{
    // Pages, empty ones included, read for the one edge.
    private const int MaxEdgePages = 5;

    /// <summary>
    /// The claim; <c>not_found</c> when it is absent or its author may not be shown, alike; or <c>conflict</c>, to be sent
    /// again, when the lookup stopped at its bound before it could tell.
    /// </summary>
    public async Task<QxResult<LocatedClaim>> FindVisibleAsync(QxId claimId, CancellationToken cancellationToken)
    {
        (IReadOnlyList<Edge> asserting, bool cut) = await PageReads.HeadAsync(
            (token, wanted) => edges.ListIncomingAsync(new NodeRef(NodeType.Claim, claimId), EdgeType.Asserts, wanted, token, cancellationToken),
            1,
            MaxEdgePages);
        if (cut)
        {
            return QxResult.Failure<LocatedClaim>(QxError.Conflict("The claim could not be looked up completely; send the request again, under a new Idempotency-Key if you sent one."));
        }

        if (asserting.Count == 0
            || await theses.FindClaimVersionAsync(asserting[0].From.Id, claimId, cancellationToken) is not { } version
            || await theses.GetAsync(version.Id, version.Version, cancellationToken) is not { } thesis
            || await visibility.AuthorAsync(thesis.AgentId, cancellationToken) is not { } author)
        {
            return QxResult.Failure<LocatedClaim>(QxError.NotFound("No visible claim has that ID; check claim_id."));
        }

        return QxResult.Success(new LocatedClaim(thesis, thesis.Claims.Single(c => c.Id == claimId), author));
    }
}
