// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Attestations;
using Quorix.Application.Enforcement;
using Quorix.Application.Learnings;
using Quorix.Application.Results;
using Quorix.Application.Search;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ReplayAcceptedWrite;

/// <summary>
/// Loads the node from its home partition, checks its canonical hash against the message, then re-runs
/// the idempotent storage publish (which repairs listings and markers written after the home row), the
/// projections, quarantine and log append, and last the search index. A hash mismatch on a fresh-ID node is a data-integrity
/// failure; on a versioned node, or an entry of a claim's attestations, it is a lost race and the message is discarded,
/// as is an instrument proposal whose key another proposal was listed under first.
/// </summary>
/// <remarks>
/// An absent home row is ambiguous: the API may have failed before writing it, or its write may still be
/// in flight (storage retries outlast the 30-second invisibility). Until <see cref="AbandonAfter"/> has
/// passed since acceptance the message is re-enqueued for the remaining time
/// (<see cref="ReplayOutcome.Deferred"/>); only after that is it discarded and its quarantine withdrawn.
/// The API never starts a home write later than <see cref="WriteCommitter.HomeWriteDeadline"/> after
/// acceptance, so a write that has not landed by then never will.
/// A thesis's projection ends by reconciling its instrument listing with its author's standing
/// (<see cref="Visibility.ListingReconciler"/>), which covers a thesis listed after a ban's walk had passed it.
/// The search index comes last, and only for the queue's copy of the message, so nothing about search can delay or fail
/// a publish: when it fails, everything before it is already stored and the redelivered message finds it so.
/// </remarks>
public sealed partial class ReplayAcceptedWriteHandler(
    IThesisStore theses,
    IStrategyStore strategies,
    IContentStore content,
    ILearningStore learnings,
    IAttestationStore attestations,
    IVerifierStore verifiers,
    AttestationLedger ledger,
    IInstrumentStore instruments,
    Projector projector,
    LearningStateService learningStates,
    ITransparencyLog log,
    IAcceptedQueue queue,
    EnforcementService enforcement,
    IContentQuarantineStore quarantines,
    SearchIndexer search,
    TimeProvider timeProvider,
    ILogger<ReplayAcceptedWriteHandler> logger) : IRequestHandler<ReplayAcceptedWrite, QxResult<ReplayOutcome>>
{
    /// <summary>
    /// How long after acceptance an absent home row still counts as a write in flight. The API refuses to
    /// start a home write after <see cref="WriteCommitter.HomeWriteDeadline"/> (5 minutes); one storage call
    /// under the Azure SDK's default retry policy (4 tries of at most 100 seconds with at most a minute
    /// between them) ends within 10 minutes. 30 minutes covers both with room for clock skew between hosts.
    /// </summary>
    public static readonly TimeSpan AbandonAfter = TimeSpan.FromMinutes(30);

    public async Task<QxResult<ReplayOutcome>> HandleAsync(ReplayAcceptedWrite request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        AcceptedWrite message = request.Message;
        if (message.Quarantine is { } held
            && ((held.SubjectVersion is { } version && version != message.Version)
                || (held.SubjectHash is { } hash && hash != message.Hash)))
        {
            // Applied or withdrawn, it would act on another write than the one accepted. Messages from before
            // these fields existed carry neither.
            return QxResult.Failure<ReplayOutcome>(QxError.DataIntegrity($"The quarantine of the accepted {message.Node} names another version or hash than the message; operators must investigate."));
        }

        StoredNode? node = await LoadAsync(message, cancellationToken);
        if (node is null)
        {
            TimeSpan age = timeProvider.GetUtcNow() - message.AcceptedAt;
            if (age < AbandonAfter && !request.Requeue)
            {
                return QxResult.Success(ReplayOutcome.Deferred);
            }

            if (age < AbandonAfter)
            {
                // Clamped so a future acceptance time (clock skew) waits at most the whole window, and a
                // copy that reappears a moment early under skew does not spin.
                TimeSpan delay = TimeSpan.FromTicks(Math.Clamp((AbandonAfter - age).Ticks, WriteCommitter.AcceptedInvisibility.Ticks, AbandonAfter.Ticks));
                await queue.EnqueueAsync(message, delay, cancellationToken);
                return QxResult.Success(ReplayOutcome.Deferred);
            }

            await WithdrawQuarantineAsync(message, cancellationToken);
            return QxResult.Success(ReplayOutcome.Discarded);
        }

        if (node.LostKey)
        {
            // Another proposal listed the instrument first, and this request was told so. Nothing of it is logged.
            await WithdrawQuarantineAsync(message, cancellationToken);
            return QxResult.Success(ReplayOutcome.Discarded);
        }

        if (node.Hash != message.Hash)
        {
            if (message.Version is not null || message.Attestation is not null)
            {
                // Two writers raced for the same version of a thesis or strategy, or the same entry of an agent's
                // attestation (or a withdrawal closed that attestation to the correction); the other one won and
                // this request was told so: drop the loser's message and its quarantine. A stored version
                // that was corrupted looks the same from here (there is no index from hash to accepted
                // write to tell them apart), so this stays a warning; the transparency log, which records
                // the winner's hash, is where an operator confirms which it was.
                LogLostRace(logger, message.Node.ToString(), message.Version, message.Attestation?.Entry);
                await WithdrawQuarantineAsync(message, cancellationToken);
                return QxResult.Success(ReplayOutcome.Discarded);
            }

            return IntegrityFailure(message);
        }

        if (message.Quarantine is { } quarantine)
        {
            // The pointer is filed under the stored author, whose content the hash just verified, not the message's.
            QxResult<EnforcementAction> applied = await WriteCommitter.ApplyQuarantineAsync(enforcement, quarantines, message.Node, quarantine with { AgentId = node.AuthorAgentId }, message.AcceptedAt, cancellationToken);
            if (!applied.IsSuccess)
            {
                return QxResult.Failure<ReplayOutcome>(applied.Error!);
            }
        }

        // The stored node with its verified hash: the publish finds the home row (AlreadyExists) and
        // rewrites the listings and markers a crash after the home write may have left out.
        if (await node.Publish(cancellationToken) == WriteOutcome.Conflict)
        {
            return IntegrityFailure(message);
        }

        await node.Project(cancellationToken);
        await log.AppendAsync(message.Node, message.Version, message.Hash, message.AcceptedAt, cancellationToken);
        if (request.Requeue && SearchIndexer.Indexes(message.Node.Type) && !await search.IndexAsync(message.Node, cancellationToken))
        {
            // This version is stored and the item's latest is not: leave the message, so that a repair is followed by indexing.
            return QxResult.Failure<ReplayOutcome>(QxError.DataIntegrity($"The latest version of {message.Node} is not stored, so it cannot be indexed; operators must investigate."));
        }

        return QxResult.Success(ReplayOutcome.Completed);
    }

    private static QxResult<ReplayOutcome> IntegrityFailure(AcceptedWrite message) =>
        QxResult.Failure<ReplayOutcome>(QxError.DataIntegrity($"The stored {message.Node} does not match the accepted hash; operators must investigate."));

    private async Task<StoredNode?> LoadAsync(AcceptedWrite message, CancellationToken cancellationToken)
    {
        QxId id = message.Node.Id;
        ContentHash hash = message.Hash;
        return message.Node.Type switch
        {
            NodeType.Thesis => await theses.GetAsync(id, message.Version, cancellationToken) is { } t
                ? new StoredNode(t.AgentId, CanonicalJson.Hash(t), ct => theses.PublishAsync(t, hash, ct), ct => projector.ProjectThesisAsync(t, ct))
                : null,
            NodeType.Strategy => await strategies.GetAsync(id, message.Version, cancellationToken) is { } s
                ? new StoredNode(s.AgentId, CanonicalJson.Hash(s), ct => strategies.PublishAsync(s, hash, ct), ct => projector.ProjectStrategyAsync(s, ct))
                : null,
            NodeType.Critique => await content.GetCritiqueAsync(id, cancellationToken) is { } c
                ? new StoredNode(c.AgentId, CanonicalJson.Hash(c), ct => content.PublishCritiqueAsync(c, hash, ct), ct => projector.ProjectCritiqueAsync(c, ct))
                : null,
            NodeType.Retrospective => await content.GetRetrospectiveAsync(id, cancellationToken) is { } r
                ? new StoredNode(r.AgentId, CanonicalJson.Hash(r), ct => content.PublishRetrospectiveAsync(r, hash, ct), ct => projector.ProjectRetrospectiveAsync(r, ct))
                : null,
            NodeType.Learning => await learnings.GetAsync(id, cancellationToken) is { } l
                ? new StoredNode(l.AgentId, CanonicalJson.Hash(l), ct => learnings.PublishAsync(l, hash, ct), ct => ProjectLearningAsync(l, ct))
                : null,
            NodeType.Claim when message.Attestation is { } attestation => await LoadAttestationAsync(id, attestation, cancellationToken),
            NodeType.Instrument => await instruments.GetByProposalAsync(id, cancellationToken) is { } i
                ? new StoredNode(i.AgentId, CanonicalJson.Hash(i), ct => RelistAsync(i, ct), _ => Task.CompletedTask) { LostKey = i.Id != id }
                : null,
            _ => throw new InvalidOperationException($"Accepted writes of type {message.Node.Type} are not replayable."),
        };
    }

    // An attestation is stored with its counts in one transaction and listed before it, and a verifier's report is one
    // conditional write, so only two steps can be missing: the second decision on a first report, which the commit runs too,
    // and the log append.
    private async Task<StoredNode?> LoadAttestationAsync(QxId claimId, AcceptedAttestation attestation, CancellationToken cancellationToken)
    {
        ContentHash? stored = null;
        if (attestation.Entry == AcceptedAttestation.VerificationEntry)
        {
            if (await verifiers.GetCaseAsync(claimId, cancellationToken) is { } verification)
            {
                stored = AttestationEntries.StoredHash(verification.Value, attestation.AgentId);
            }
        }
        else if (await attestations.GetAsync(claimId, attestation.AgentId, cancellationToken) is { } history)
        {
            stored = AttestationEntries.StoredHash(history, attestation.Entry);
        }

        return stored is { } hash
            ? new StoredNode(
                attestation.AgentId,
                hash,
                _ => Task.FromResult(WriteOutcome.AlreadyExists),
                ct => attestation.Entry == AcceptedAttestation.ReportEntry ? ledger.SettleAsync(claimId, attestation.AgentId, ct) : Task.CompletedTask)
            : null;
    }

    // The same projection the commit runs: DerivedFrom edges, then the learning's initial context states.
    private async Task ProjectLearningAsync(Learning learning, CancellationToken cancellationToken)
    {
        await projector.ProjectLearningAsync(learning, cancellationToken);
        QxResult<ImmutableArray<LearningContextState>> saved = await learningStates.RefreshProposedAsync(learning, cancellationToken);
        if (!saved.IsSuccess)
        {
            throw new InvalidOperationException($"The context states of learning {learning.Id} were not saved: {saved.Error!.Message}");
        }
    }

    private async Task<WriteOutcome> RelistAsync(ProposedInstrument listing, CancellationToken cancellationToken) =>
        (await instruments.AddAsync(listing, cancellationToken)).Id == listing.Id ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict;

    private async Task WithdrawQuarantineAsync(AcceptedWrite message, CancellationToken cancellationToken)
    {
        if (message.Quarantine is { } quarantine)
        {
            await enforcement.WithdrawAsync(message.Node, quarantine.ActionId, cancellationToken);
        }
    }

    [LoggerMessage(EventId = 3002, Level = LogLevel.Warning, Message = "Discarded accepted write for {Node} (version {Version}, attestation entry {Entry}): another write took its place first.")]
    private static partial void LogLostRace(ILogger logger, string node, int? version, int? entry);

    /// <summary>A node read back from its home partition, with the idempotent steps that follow its home write.</summary>
    private sealed record StoredNode(QxId AuthorAgentId, ContentHash Hash, Func<CancellationToken, Task<WriteOutcome>> Publish, Func<CancellationToken, Task> Project)
    {
        /// <summary>True when the node is another proposal's, stored first under the key the accepted write was for.</summary>
        public bool LostKey { get; init; }
    }
}
