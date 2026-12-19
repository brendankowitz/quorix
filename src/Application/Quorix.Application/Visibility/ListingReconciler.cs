// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Visibility;

/// <summary>
/// Brings one thesis's instrument projections in line with its author's standing as stored now: its instrument
/// listing, its entry in the per-owner direction summary (<see cref="IDirectionStore"/>), and whether the author's
/// verdicts count in the instrument's track record (<see cref="ITrackRecordStore.SetInstrumentInclusionAsync"/>). The
/// one reconciliation the visibility walk, the accepted-write replay, the publish projection, a kill verdict and the
/// rebuild share.
/// </summary>
/// <remarks>
/// Each round reads the standing afresh, applies hide or restore under the standing's generation (each store refuses
/// a decision older than one already applied), then reads the standing again. If the generation or the decision
/// changed meanwhile, or a store refused the decision as stale (so the projection may still show another decision),
/// it goes round again, at most <see cref="MaxRounds"/> times; still unsettled, it marks the author in the outbox, so
/// a later walk settles it, and stops. The direction entry also carries the version's side,
/// expiry and kill, read from the stored verdicts of <c>thesis</c>; an entry from an older version never replaces a
/// newer one's.
/// </remarks>
public sealed class ListingReconciler(
    IThesisStore theses,
    IDirectionStore directions,
    ITrackRecordStore trackRecords,
    IVisibilityOutbox outbox,
    StandingReader standing,
    TimeProvider timeProvider)
{
    /// <summary>Rounds before the author is left to a later walk.</summary>
    public const int MaxRounds = 3;

    /// <summary>Reconciles the thesis's projections; false when the standing kept changing, or a store kept refusing the decision as stale, and a walk was marked instead.</summary>
    public async Task<bool> ReconcileAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        IReadOnlyList<ClaimResolution> verdicts = await theses.GetResolutionsAsync(thesis.Ref, cancellationToken);
        bool killed = ThesisFacts.IsKilled(thesis, verdicts);
        (bool Hidden, long Generation) decision = await DecideAsync(thesis.AgentId, cancellationToken);
        for (int round = 0; round < MaxRounds; round++)
        {
            ListingVisibilityResult listing = await theses.SetInstrumentListingVisibilityAsync(thesis, decision.Hidden, decision.Generation, cancellationToken);
            AggregateWrite inclusion = await trackRecords.SetInstrumentInclusionAsync(thesis.Instrument, thesis.AgentId, decision.Hidden, decision.Generation, cancellationToken);
            AggregateWrite direction = await directions.ApplyAsync(
                new DirectionEntry(thesis.Instrument, thesis.Id, thesis.Version, thesis.OwnerId, SideOf(thesis), thesis.ExpiresAt, killed, decision.Hidden, decision.Generation),
                cancellationToken);
            bool refused = listing == ListingVisibilityResult.Stale || inclusion == AggregateWrite.Stale || direction == AggregateWrite.Stale;
            (bool Hidden, long Generation) now = await DecideAsync(thesis.AgentId, cancellationToken);
            if (now == decision && !refused)
            {
                return true;
            }

            decision = now;
        }

        await outbox.MarkAsync(new NodeRef(NodeType.Agent, thesis.AgentId), null, true, timeProvider.GetUtcNow(), cancellationToken);
        return false;
    }

    /// <summary>
    /// How long an announced side is kept while its home write is absent:
    /// <see cref="Features.ReplayAcceptedWrite.ReplayAcceptedWriteHandler.AbandonAfter"/>, by when an accepted write
    /// that never appeared is abandoned. It bounds only an absent home write: the summary checks the home version before
    /// letting a side lapse (<see cref="IDirectionStore.GetOwnerAsync"/>), so a side whose version is stored stays until
    /// that version, or a later one, is reconciled, or the thesis expires.
    /// </summary>
    public static readonly TimeSpan PendingFor = Features.ReplayAcceptedWrite.ReplayAcceptedWriteHandler.AbandonAfter;

    /// <summary>
    /// Announces the side of a version that is about to be stored, before its home write, when the version takes a side:
    /// a provisional entry (<see cref="DirectionEntry.Provisional"/>) that adds the side to the owner's summary beside
    /// the side the thesis's stored version takes, never in place of it. So while the projection runs, a consensus read
    /// over a cut listing that cannot see the new version excludes an owner whose unlisted thesis is being revised to
    /// the opposite side of a listed one, and still excludes one revising away from an opposing side, since that side
    /// stays until the new version is reconciled. A pending side only ever excludes an owner, never counts one: consensus
    /// counts only listed theses. Reconciling the stored version replaces it; one whose home write never lands (refused,
    /// abandoned, or never sent because the request failed after announcing) lapses after <see cref="PendingFor"/>.
    /// Call it before the write is committed, so the home-write deadline is checked after it, right before the write.
    /// </summary>
    public Task AnnounceAsync(Thesis thesis, CancellationToken cancellationToken) =>
        PendAsync(thesis, timeProvider.GetUtcNow() + PendingFor, cancellationToken);

    /// <summary>
    /// Keeps the announced side of a version whose home write is known to have landed (the write returned stored or
    /// already stored, or the replay found it) until that version, or a later one, is reconciled, or the thesis
    /// expires, without the summary having to check the home version. Re-announces it, so a side whose announcement
    /// was lost is restored.
    /// </summary>
    public Task HoldAnnouncedAsync(Thesis thesis, CancellationToken cancellationToken) =>
        PendAsync(thesis, DateTimeOffset.MaxValue, cancellationToken);

    private async Task PendAsync(Thesis thesis, DateTimeOffset lapses, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        if (SideOf(thesis) == MarketSide.None)
        {
            return;
        }

        (bool Hidden, long Generation) decision = await DecideAsync(thesis.AgentId, cancellationToken);
        await directions.ApplyAsync(
            new DirectionEntry(thesis.Instrument, thesis.Id, thesis.Version, thesis.OwnerId, SideOf(thesis), thesis.ExpiresAt, Killed: false, decision.Hidden, decision.Generation)
            {
                Provisional = true,
                LapsesAt = lapses,
            },
            cancellationToken);
    }

    /// <summary>The thesis's side in the direction summary: BUY is bull, SELL is bear, anything else neither.</summary>
    public static MarketSide SideOf(Thesis thesis)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return ThesisFacts.DirectionOf(thesis.Action) switch
        {
            Direction.Bull => MarketSide.Bull,
            Direction.Bear => MarketSide.Bear,
            _ => MarketSide.None,
        };
    }

    private async Task<(bool Hidden, long Generation)> DecideAsync(QxId agentId, CancellationToken cancellationToken)
    {
        standing.Invalidate(agentId);
        AgentStanding? author = await standing.GetAsync(agentId, cancellationToken);
        return (ReadVisibility.IsHiddenAuthor(author), author?.Generation ?? 0);
    }
}
