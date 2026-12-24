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
/// one reconciliation the visibility walk, the accepted-write replay, the publish projection, a close, a kill verdict and the
/// rebuild share.
/// </summary>
/// <remarks>
/// Each round reads the standing afresh, applies hide or restore under the standing's generation (each store refuses
/// a decision older than one already applied), then reads the standing again. If the generation or the decision
/// changed meanwhile, or a store refused the decision as stale (so the projection may still show another decision),
/// it goes round again, at most <see cref="MaxRounds"/> times; still unsettled, it marks the author in the outbox, so
/// a later walk settles it, and stops. The direction entry also carries the version's side,
/// expiry and whether it is closed, read from <c>thesis</c> and its stored verdicts; an entry from an older version never replaces a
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

        // The summary never takes a kill back, so it waits for the official verdict: one can still reject what trusted
        // verifiers found met. Until then such a thesis keeps its owner on its side there, which only a listing cut at its maximum reads.
        bool closed = thesis.ClosedAt is not null || ThesisFacts.IsKilled(thesis, [.. verdicts.Where(v => v.Verification.Level != VerificationLevel.Verified)]);
        (bool Hidden, long Generation) decision = await DecideAsync(thesis.AgentId, cancellationToken);
        for (int round = 0; round < MaxRounds; round++)
        {
            ListingVisibilityResult listing = await theses.SetInstrumentListingVisibilityAsync(thesis, decision.Hidden, decision.Generation, cancellationToken);
            AggregateWrite inclusion = await trackRecords.SetInstrumentInclusionAsync(thesis.Instrument, thesis.AgentId, decision.Hidden, decision.Generation, cancellationToken);
            AggregateWrite direction = await directions.ApplyAsync(
                new DirectionEntry(thesis.Instrument, thesis.Id, thesis.Version, thesis.OwnerId, SideOf(thesis), thesis.ExpiresAt, closed, decision.Hidden, decision.Generation),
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
