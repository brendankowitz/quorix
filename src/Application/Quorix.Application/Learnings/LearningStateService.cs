// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Learnings;

/// <summary>
/// Re-evaluates a learning's status in one context from the retrospectives linked to it there
/// (derived_from = supports, contradicted_by = contradicts) and saves it with an ETag check. Only
/// retrospectives in that exact context count; relevance votes never change status.
/// </summary>
/// <remarks>
/// Each retrospective counts with weight 1 here; reputation weighting is applied by the scoring worker
/// when it recomputes states. The evidence date is the retrospective's publish time.
/// </remarks>
public sealed partial class LearningStateService(
    ILearningStore learnings,
    IEdgeStore edges,
    IContentStore content,
    TimeProvider timeProvider,
    ILogger<LearningStateService> logger)
{
    public const int MaxSaveAttempts = 5;

    /// <summary>The saved state, or <see cref="QxErrorCodes.DataIntegrity"/> when the stored evidence is inconsistent.</summary>
    /// <remarks>
    /// Each attempt reads the stored state's token before it reads the evidence, and a failed conditional
    /// save starts a new attempt that reads both again. A state computed from evidence older than the
    /// token it is saved against therefore never replaces a state computed from newer evidence.
    /// </remarks>
    public async Task<QxResult<LearningContextState>> RefreshAsync(Learning learning, Context context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(context);

        for (int attempt = 0; attempt < MaxSaveAttempts; attempt++)
        {
            Versioned<LearningContextState>? current = await learnings.GetStateAsync(learning.Id, context.Hash, cancellationToken);
            DateTimeOffset now = timeProvider.GetUtcNow();
            IReadOnlyList<RetroEvidence> evidence = await ReadEvidenceAsync(learning, context, cancellationToken);

            LearningAssessment assessment;
            try
            {
                assessment = LearningLifecycle.Evaluate(learning.Direction, evidence, now);
            }
            catch (ArgumentException exception)
            {
                // The lifecycle refuses a retrospective linked twice with different details. Agents cannot
                // cause this through the API (the link handler reserves one stance per retrospective), so it
                // means stored data disagrees with itself: alert operators instead of computing a status from it.
                LogIntegrityAlert(logger, learning.Id, context.Hash, exception);
                return QxResult.Failure<LearningContextState>(QxError.DataIntegrity("This learning's evidence is inconsistent in storage; operators have been alerted. Try again later."));
            }

            LearningContextState state = new(learning.Id, context, assessment.Status, assessment.SupportingRetrospectives, assessment.ContradictingRetrospectives, assessment.Reason, now);
            ConditionalWriteResult result = await learnings.SaveStateAsync(state, current?.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.Updated)
            {
                return QxResult.Success(state);
            }
        }

        return QxResult.Failure<LearningContextState>(QxError.Conflict("The learning's status changed at the same time; send the request again."));
    }

    /// <summary>
    /// The states a proposed learning starts with: one in its own context and one in the context of each
    /// retrospective it derives from. Part of the learning's projection, run by the commit and again by the
    /// accepted-write replay after a crash; idempotent, since each refresh recomputes from stored evidence.
    /// Run it after the learning's DerivedFrom edges are written, or they are not counted.
    /// </summary>
    /// <returns>The saved states, or the first refresh's failure.</returns>
    public async Task<QxResult<ImmutableArray<LearningContextState>>> RefreshProposedAsync(Learning learning, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        List<Context> contexts = [learning.Context];
        foreach (QxId id in learning.DerivedFrom.Distinct())
        {
            if (await content.GetRetrospectiveAsync(id, cancellationToken) is { } retrospective)
            {
                contexts.Add(retrospective.Context);
            }
        }

        ImmutableArray<LearningContextState>.Builder saved = ImmutableArray.CreateBuilder<LearningContextState>();
        foreach (Context context in contexts.DistinctBy(c => c.Hash))
        {
            QxResult<LearningContextState> state = await RefreshAsync(learning, context, cancellationToken);
            if (!state.IsSuccess)
            {
                return QxResult.Failure<ImmutableArray<LearningContextState>>(state.Error!);
            }

            saved.Add(state.Value);
        }

        return QxResult.Success(saved.ToImmutable());
    }

    private async Task<IReadOnlyList<RetroEvidence>> ReadEvidenceAsync(Learning learning, Context context, CancellationToken cancellationToken)
    {
        List<RetroEvidence> evidence = [];
        NodeRef node = new(NodeType.Learning, learning.Id);
        foreach ((EdgeType type, EvidenceStance stance) in new[] { (EdgeType.DerivedFrom, EvidenceStance.Supports), (EdgeType.ContradictedBy, EvidenceStance.Contradicts) })
        {
            string? token = null;
            do
            {
                Page<Edge> page = await edges.ListOutgoingAsync(node, type, 100, token, cancellationToken);
                foreach (Edge edge in page.Items)
                {
                    Retrospective? retrospective = await content.GetRetrospectiveAsync(edge.To.Id, cancellationToken);
                    if (retrospective is not null && retrospective.Context.Hash == context.Hash)
                    {
                        evidence.Add(new RetroEvidence(retrospective.Id, retrospective.OwnerId, retrospective.Instrument, stance, 1.0, retrospective.PublishedAt));
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null);
        }

        return evidence;
    }

    [LoggerMessage(EventId = 3001, Level = LogLevel.Error, Message = "Data integrity alert: learning {LearningId} has inconsistent evidence in context {ContextHash}.")]
    private static partial void LogIntegrityAlert(ILogger logger, QxId learningId, string contextHash, Exception exception);
}
