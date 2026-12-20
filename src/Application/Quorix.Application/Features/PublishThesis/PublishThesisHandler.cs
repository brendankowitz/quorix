// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.PublishThesis;

/// <summary>
/// Builds the thesis with fresh IDs, hashes its canonical JSON, then commits it through the accepted
/// queue as one atomic home-partition write (INV-12).
/// </summary>
public sealed class PublishThesisHandler(
    StandingReader standing,
    IStrategyStore strategies,
    NodeReader nodes,
    IThesisStore theses,
    IQxIdGenerator ids,
    IClaimDeadlines deadlines,
    WriteCommitter committer,
    Projector projector,
    InstrumentDirectory instruments,
    TimeProvider timeProvider) : IRequestHandler<PublishThesis, QxResult<WriteReceipt>>
{
    public async Task<QxResult<WriteReceipt>> HandleAsync(PublishThesis request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);

        if (await strategies.GetAsync(request.Content.Strategy.Id, request.Content.Strategy.Version, cancellationToken) is not { } declared
            || !await nodes.IsVisibleAsync(declared.AgentId, cancellationToken))
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid("strategy", "Declare a published strategy version; publish one with qx_propose_strategy first."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        ThesisContent content = request.Content with { Context = instruments.CompleteThesisContext(request.Content.Context, request.Instrument) };
        (Thesis? thesis, IReadOnlyList<ValidationError> errors) = ThesisBuilder.Build(
            content, request.Instrument, ThesisIdentity.New(ids, content), request.AgentId, ownerId, now, deadlines, null);
        return thesis is null
            ? QxResult.Failure<WriteReceipt>(QxError.Invalid(errors))
            : await ThesisWrites.CommitAsync(thesis, theses, committer, projector, cancellationToken);
    }
}
