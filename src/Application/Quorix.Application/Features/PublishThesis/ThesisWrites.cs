// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Results;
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
        CancellationToken cancellationToken)
    {
        ContentHash hash = CanonicalJson.Hash(thesis);
        QxResult<WriteReceipt> result = await committer.CommitAsync(
            new PendingWrite(
                new NodeRef(NodeType.Thesis, thesis.Id),
                thesis.Version,
                hash,
                thesis.PublishedAt,
                ct => theses.PublishAsync(thesis, hash, ct),
                ct => projector.ProjectThesisAsync(thesis, ct)),
            cancellationToken);

        return result.IsSuccess
            ? QxResult.Success(result.Value with
            {
                Children =
                [
                    .. thesis.Claims.Select(c => new NodeRef(NodeType.Claim, c.Id)),
                    .. thesis.Evidence.Select(e => new NodeRef(NodeType.Evidence, e.Id)),
                ],
            })
            : result;
    }
}
