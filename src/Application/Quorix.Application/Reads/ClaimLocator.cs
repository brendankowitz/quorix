// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>Finds a claim by its ID alone, through the edge from the thesis that asserts it. Four reads and the author's.</summary>
public sealed class ClaimLocator(IEdgeStore edges, IThesisStore theses, ReadVisibility visibility)
{
    /// <summary>The claim, or null when it is absent or its author may not be shown, alike.</summary>
    public async Task<LocatedClaim?> FindVisibleAsync(QxId claimId, CancellationToken cancellationToken)
    {
        Page<Edge> asserting = await edges.ListIncomingAsync(new NodeRef(NodeType.Claim, claimId), EdgeType.Asserts, 1, null, cancellationToken);
        if (asserting.Items.Count == 0
            || await theses.FindClaimVersionAsync(asserting.Items[0].From.Id, claimId, cancellationToken) is not { } version
            || await theses.GetAsync(version.Id, version.Version, cancellationToken) is not { } thesis
            || await visibility.AuthorAsync(thesis.AgentId, cancellationToken) is not { } author)
        {
            return null;
        }

        return new LocatedClaim(thesis, thesis.Claims.Single(c => c.Id == claimId), author);
    }
}
