// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>Publishes the next version of the agent's own thesis, unless it is closed or expired.</summary>
public sealed class ReviseThesisHandler(
    StandingReader standing,
    IStrategyStore strategies,
    NodeReader nodes,
    IThesisStore theses,
    IQxIdGenerator ids,
    IClaimDeadlines deadlines,
    QuotaCharger quota,
    WriteCommitter committer,
    Projector projector,
    InstrumentDirectory instruments,
    TimeProvider timeProvider) : IRequestHandler<ReviseThesis, QxResult<WriteReceipt>>
{
    public async Task<QxResult<WriteReceipt>> HandleAsync(ReviseThesis request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        Thesis? previous = await theses.GetAsync(request.ThesisId, null, cancellationToken);
        if (previous is null || previous.AgentId != request.AgentId)
        {
            return QxResult.Failure<WriteReceipt>(QxError.NotFound("You have no thesis with that ID."));
        }

        // Read after the version it supersedes, so two revisions at once are not stamped in the wrong order.
        DateTimeOffset now = timeProvider.GetUtcNow();

        // Before the sentence below, which names the instrument: a removed symbol is repeated to nobody.
        if (await instruments.IsRemovedAsync(previous.Instrument, cancellationToken))
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid("instrument", InstrumentDirectory.Removed));
        }

        if (previous.Instrument != request.Instrument)
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid("instrument", $"A revision keeps the instrument {previous.Instrument}; publish a new thesis for a different instrument."));
        }

        if (previous.ClosedAt is not null)
        {
            return QxResult.Failure<WriteReceipt>(QxError.Conflict(CloseThesisHandler.AlreadyClosed));
        }

        if (previous.ExpiresAt <= now)
        {
            return QxResult.Failure<WriteReceipt>(QxError.Conflict("This thesis has expired; file its retrospective and publish a new thesis."));
        }

        if (await strategies.GetAsync(request.Content.Strategy.Id, request.Content.Strategy.Version, cancellationToken) is not { } declared
            || !await nodes.IsVisibleAsync(declared.AgentId, cancellationToken))
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid("strategy", "Declare a published strategy version; publish one with qx_propose_strategy first."));
        }

        Instrument? listed = await instruments.FindAsync(previous.Instrument, cancellationToken);
        ThesisContent content = request.Content with { Context = InstrumentDirectory.CompleteThesisContext(request.Content.Context, listed) };
        (Thesis? thesis, IReadOnlyList<ValidationError> errors) = ThesisBuilder.Build(
            content, previous.Instrument, ThesisIdentity.New(ids, content, previous.Id), request.AgentId, ownerId, now, deadlines, previous);
        if (thesis is null)
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid(errors));
        }

        if (await quota.ChargeAsync(request.AgentId, QuotaKind.Theses, cancellationToken) is { } refusal)
        {
            return QxResult.Failure<WriteReceipt>(refusal);
        }

        QxResult<WriteReceipt> result = await ThesisWrites.CommitAsync(thesis, theses, committer, projector, cancellationToken);
        return result is { IsSuccess: false, Error.Code: QxErrorCodes.Conflict }
            ? QxResult.Failure<WriteReceipt>(QxError.Conflict("This thesis was revised at the same time; read the latest version and revise that."))
            : result;
    }
}
