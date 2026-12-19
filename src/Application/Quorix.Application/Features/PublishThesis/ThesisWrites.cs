// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Results;
using Quorix.Application.Visibility;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.PublishThesis;

/// <summary>The commit shared by publishing and revising a thesis.</summary>
internal static class ThesisWrites
{
    public static async Task<QxResult<WriteReceipt>> CommitAsync(
        Thesis thesis,
        IThesisStore theses,
        WriteCommitter committer,
        Projector projector,
        ListingReconciler listings,
        CancellationToken cancellationToken)
    {
        ContentHash hash = CanonicalJson.Hash(thesis);
        return await committer.CommitAsync(
            new PendingWrite(
                new NodeRef(NodeType.Thesis, thesis.Id),
                thesis.Version,
                hash,
                thesis.PublishedAt,
                async ct =>
                {
                    // The side first, so the direction summary never lacks a side a stored version takes; held once the
                    // version is stored, so a delayed projection cannot let it lapse before it is reconciled.
                    await listings.AnnounceAsync(thesis, ct);
                    WriteOutcome outcome = await theses.PublishAsync(thesis, hash, ct);
                    if (outcome != WriteOutcome.Conflict)
                    {
                        await listings.HoldAnnouncedAsync(thesis, ct);
                    }

                    return outcome;
                },
                ct => projector.ProjectThesisAsync(thesis, ct))
            {
                Children =
                [
                    .. thesis.Claims.Select(c => new NodeRef(NodeType.Claim, c.Id)),
                    .. thesis.Evidence.Select(e => new NodeRef(NodeType.Evidence, e.Id)),
                ],
            },
            cancellationToken);
    }
}
