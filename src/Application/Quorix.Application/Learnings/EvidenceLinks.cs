// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Learnings;

/// <summary>
/// Writes an evidence link (the edge, then its evidence decision and the refreshed state) under a durable obligation,
/// so a crash between the edge and the decision cannot leave a link the tally never counts: evidence links have no
/// accepted-write replay, and reads use only the tally. The obligation (<see cref="IJobCheckpointStore"/>, job
/// <see cref="Job"/>, key <c>{learning}:{retrospective}</c>) is recorded before the edge and settled, at the version
/// recorded, only once the decision and state were written or refused on the stored data (an integrity conflict,
/// alerted as event 3001, which repeating cannot change); a fault or any other refusal (a state save that kept
/// conflicting) leaves it for the sweep. The scheduled visibility-outbox job finishes any left
/// over (<see cref="FinishPendingAsync"/>). Writing a link again is idempotent, so a finish racing the request is
/// harmless.
/// </summary>
public sealed partial class EvidenceLinks(
    ILearningStore learnings,
    IContentStore content,
    IEdgeStore edges,
    LearningStateService states,
    IJobCheckpointStore checkpoints,
    TimeProvider timeProvider,
    ILogger<EvidenceLinks> logger)
{
    /// <summary>The obligations' job name.</summary>
    public const string Job = "learning-evidence-links";

    /// <summary>The saved position of the scan that finishes left-over obligations.</summary>
    public const string Scan = "learning-evidence-links-scan";

    /// <summary>How long an obligation is left to the request that recorded it before a sweep finishes it.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

    /// <summary>The most obligations one sweep finishes.</summary>
    public const int MaxPerRun = 100;

    /// <summary>The most obligation pages one sweep reads, empty ones included: a store may return a page with none and a token.</summary>
    public const int MaxPagesPerRun = 20;

    private const int PageSize = 50;

    /// <summary>Writes the link with <paramref name="stance"/> and returns the refreshed state.</summary>
    public async Task<QxResult<LearningContextState>> WriteAsync(Learning learning, Retrospective retrospective, EdgeType stance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        ArgumentNullException.ThrowIfNull(retrospective);
        JobObligation obligation = new(
            Key(learning.Id, retrospective.Id),
            string.Create(CultureInfo.InvariantCulture, $"{(int)stance}|{timeProvider.GetUtcNow().UtcTicks}"));
        VersionToken recorded = await checkpoints.RecordObligationAsync(Job, obligation, cancellationToken);
        QxResult<LearningContextState> written = await CompleteAsync(learning, retrospective, stance, cancellationToken);
        if (IsFinal(written))
        {
            await checkpoints.SettleObligationAsync(Job, obligation.Key, recorded, cancellationToken);
        }

        return written;
    }

    /// <summary>
    /// Finishes at most <see cref="MaxPerRun"/> obligations older than <see cref="Grace"/>, reading at most
    /// <see cref="MaxPagesPerRun"/> pages, from the position the last sweep saved, wrapping at the end. Returns how many
    /// it settled.
    /// </summary>
    public async Task<int> FinishPendingAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        Versioned<string?>? saved = await checkpoints.GetAsync(Scan, cancellationToken);
        string? token = saved?.Value;
        int examined = 0;
        int settled = 0;
        int pages = 0;
        try
        {
            do
            {
                Page<Versioned<JobObligation>> page = await checkpoints.ListObligationsAsync(Job, PageSize, token, cancellationToken);
                pages++;
                foreach (Versioned<JobObligation> pending in page.Items)
                {
                    examined++;
                    try
                    {
                        settled += await FinishAsync(pending, now, cancellationToken) ? 1 : 0;
                    }
                    catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                    {
                        LogFinishFailed(logger, pending.Value.Key, exception);
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null && examined < MaxPerRun && pages < MaxPagesPerRun);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            await JobFailures.TrySaveProgressAsync(checkpoints, Scan, token, saved?.Version, cancellationToken);
            throw;
        }

        await checkpoints.SaveAsync(Scan, token, saved?.Version, cancellationToken);
        return settled;
    }

    private async Task<bool> FinishAsync(Versioned<JobObligation> pending, DateTimeOffset now, CancellationToken cancellationToken)
    {
        JobObligation obligation = pending.Value;
        string[] key = obligation.Key.Split(':');
        string[] value = obligation.Value.Split('|');
        if (key is not [string learningText, string retrospectiveText]
            || value is not [string stanceText, string ticksText]
            || !QxId.TryParse(learningText, out QxId learningId)
            || !QxId.TryParse(retrospectiveText, out QxId retrospectiveId)
            || !int.TryParse(stanceText, NumberStyles.None, CultureInfo.InvariantCulture, out int stanceValue)
            || (EdgeType)stanceValue is not (EdgeType.DerivedFrom or EdgeType.ContradictedBy)
            || !long.TryParse(ticksText, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks))
        {
            throw new InvalidOperationException($"Evidence link obligation {obligation.Key} is malformed; delete its row once the link is checked by hand.");
        }

        if (new DateTimeOffset(ticks, TimeSpan.Zero) + Grace > now)
        {
            return false;
        }

        // A learning or retrospective that is gone leaves nothing to count; a refusal on the stored data was alerted.
        // Anything else that failed (a state save that kept conflicting) leaves the obligation for the next sweep.
        if (await learnings.GetAsync(learningId, cancellationToken) is { } learning
            && await content.GetRetrospectiveAsync(retrospectiveId, cancellationToken) is { } retrospective
            && !IsFinal(await CompleteAsync(learning, retrospective, (EdgeType)stanceValue, cancellationToken)))
        {
            return false;
        }

        return await checkpoints.SettleObligationAsync(Job, obligation.Key, pending.Version, cancellationToken);
    }

    private async Task<QxResult<LearningContextState>> CompleteAsync(Learning learning, Retrospective retrospective, EdgeType stance, CancellationToken cancellationToken)
    {
        await edges.AddAsync(
            new Edge(stance, new NodeRef(NodeType.Learning, learning.Id), new NodeRef(NodeType.Retrospective, retrospective.Id), timeProvider.GetUtcNow(), null),
            cancellationToken);
        return await states.RecordEvidenceAsync(learning, retrospective, stance, cancellationToken);
    }

    // Written, or refused on the stored data (an integrity conflict, which repeating cannot change): the obligation is done.
    private static bool IsFinal(QxResult<LearningContextState> written) =>
        written.IsSuccess || written.Error!.Code == QxErrorCodes.DataIntegrity;

    private static string Key(QxId learningId, QxId retrospectiveId) => $"{learningId}:{retrospectiveId}";

    [LoggerMessage(EventId = 3028, Level = LogLevel.Error, Message = "Evidence links: obligation {Key} failed on its own data; skipped, the sweep goes on.")]
    private static partial void LogFinishFailed(ILogger logger, string key, Exception exception);
}
