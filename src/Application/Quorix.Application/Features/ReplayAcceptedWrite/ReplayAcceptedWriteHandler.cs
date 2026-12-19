// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Enforcement;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ReplayAcceptedWrite;

/// <summary>
/// Loads the node from its home partition, checks its canonical hash against the message, then re-runs
/// the idempotent projections, quarantine and log append. A hash mismatch on a fresh-ID node is a
/// data-integrity failure; on a versioned node it is a lost version race and the message is discarded.
/// </summary>
public sealed partial class ReplayAcceptedWriteHandler(
    IThesisStore theses,
    IStrategyStore strategies,
    IContentStore content,
    ILearningStore learnings,
    Projector projector,
    ITransparencyLog log,
    EnforcementService enforcement,
    ILogger<ReplayAcceptedWriteHandler> logger) : IRequestHandler<ReplayAcceptedWrite, QxResult<ReplayOutcome>>
{
    public async Task<QxResult<ReplayOutcome>> HandleAsync(ReplayAcceptedWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        AcceptedWrite message = request.Message;
        QxId id = message.Node.Id;

        (object? node, Func<CancellationToken, Task>? project) = message.Node.Type switch
        {
            NodeType.Thesis => await theses.GetAsync(id, message.Version, cancellationToken) is { } t ? (t, ct => projector.ProjectThesisAsync(t, ct)) : default((object?, Func<CancellationToken, Task>?)),
            NodeType.Strategy => await strategies.GetAsync(id, message.Version, cancellationToken) is { } s ? (s, ct => projector.ProjectStrategyAsync(s, ct)) : default,
            NodeType.Critique => await content.GetCritiqueAsync(id, cancellationToken) is { } c ? (c, ct => projector.ProjectCritiqueAsync(c, ct)) : default,
            NodeType.Retrospective => await content.GetRetrospectiveAsync(id, cancellationToken) is { } r ? (r, ct => projector.ProjectRetrospectiveAsync(r, ct)) : default,
            NodeType.Learning => await learnings.GetAsync(id, cancellationToken) is { } l ? (l, ct => projector.ProjectLearningAsync(l, ct)) : default,
            _ => throw new InvalidOperationException($"Accepted writes of type {message.Node.Type} are not replayable."),
        };

        if (node is null || project is null)
        {
            await WithdrawQuarantineAsync(message, cancellationToken);
            return QxResult.Success(ReplayOutcome.Discarded);
        }

        ContentHash stored = node switch
        {
            Thesis t => CanonicalJson.Hash(t),
            Strategy s => CanonicalJson.Hash(s),
            Critique c => CanonicalJson.Hash(c),
            Retrospective r => CanonicalJson.Hash(r),
            Learning l => CanonicalJson.Hash(l),
            _ => throw new InvalidOperationException("Unreachable."),
        };
        if (stored != message.Hash)
        {
            if (message.Version is not null)
            {
                // Two writers raced for the same version of a thesis or strategy; the other one won and
                // this request was told so: drop the loser's message and its quarantine. A stored version
                // that was corrupted looks the same from here (there is no index from hash to accepted
                // write to tell them apart), so this stays a warning; the transparency log, which records
                // the winner's hash, is where an operator confirms which it was.
                LogLostVersionRace(logger, message.Node.ToString(), message.Version.Value);
                await WithdrawQuarantineAsync(message, cancellationToken);
                return QxResult.Success(ReplayOutcome.Discarded);
            }

            return QxResult.Failure<ReplayOutcome>(QxError.DataIntegrity($"The stored {message.Node} does not match the accepted hash; operators must investigate."));
        }

        if (message.Quarantine is { } quarantine)
        {
            QxResult<EnforcementAction> applied = await WriteCommitter.ApplyQuarantineAsync(enforcement, message.Node, quarantine, message.AcceptedAt, cancellationToken);
            if (!applied.IsSuccess)
            {
                return QxResult.Failure<ReplayOutcome>(applied.Error!);
            }
        }

        await project(cancellationToken);
        await log.AppendAsync(message.Node, message.Version, message.Hash, message.AcceptedAt, cancellationToken);
        return QxResult.Success(ReplayOutcome.Completed);
    }

    private async Task WithdrawQuarantineAsync(AcceptedWrite message, CancellationToken cancellationToken)
    {
        if (message.Quarantine is { } quarantine)
        {
            await enforcement.WithdrawAsync(message.Node, quarantine.ActionId, cancellationToken);
        }
    }

    [LoggerMessage(EventId = 3002, Level = LogLevel.Warning, Message = "Discarded accepted write for {Node} version {Version}: another writer stored that version first.")]
    private static partial void LogLostVersionRace(ILogger logger, string node, int version);
}
