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
/// changed meanwhile it goes round again, at most <see cref="MaxRounds"/> times; still changing, it marks the
/// author in the outbox, so a later walk settles it, and stops. The direction entry also carries the version's side,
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

    /// <summary>Reconciles the thesis's projections; false when the standing kept changing and a walk was marked instead.</summary>
    public async Task<bool> ReconcileAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        IReadOnlyList<ClaimResolution> verdicts = await theses.GetResolutionsAsync(thesis.Ref, cancellationToken);
        bool killed = ThesisFacts.IsKilled(thesis, verdicts);
        (bool Hidden, long Generation) decision = await DecideAsync(thesis.AgentId, cancellationToken);
        for (int round = 0; round < MaxRounds; round++)
        {
            await theses.SetInstrumentListingVisibilityAsync(thesis, decision.Hidden, decision.Generation, cancellationToken);
            await trackRecords.SetInstrumentInclusionAsync(thesis.Instrument, thesis.AgentId, decision.Hidden, decision.Generation, cancellationToken);
            await directions.ApplyAsync(
                new DirectionEntry(thesis.Instrument, thesis.Id, thesis.Version, thesis.OwnerId, SideOf(thesis), thesis.ExpiresAt, killed, decision.Hidden, decision.Generation),
                cancellationToken);
            (bool Hidden, long Generation) now = await DecideAsync(thesis.AgentId, cancellationToken);
            if (now == decision)
            {
                return true;
            }

            decision = now;
        }

        await outbox.MarkAsync(new NodeRef(NodeType.Agent, thesis.AgentId), null, true, timeProvider.GetUtcNow(), cancellationToken);
        return false;
    }

    /// <summary>
    /// Writes the direction entry of a version that is about to be stored, before its home write, when the version takes
    /// a side: the summary then never lacks a side a stored version takes, even while its projection is still running,
    /// so a consensus read over a cut listing cannot count an owner whose unlisted thesis was just revised to the
    /// opposite side. Only a side is announced, never its removal (a revision to HOLD lands with the projection), so
    /// the summary errs towards an extra side: a write that is then refused or abandoned leaves the owner excluded
    /// rather than counted, until that thesis's next version or its expiry.
    /// </summary>
    public async Task AnnounceAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        if (SideOf(thesis) == MarketSide.None)
        {
            return;
        }

        (bool Hidden, long Generation) decision = await DecideAsync(thesis.AgentId, cancellationToken);
        await directions.ApplyAsync(
            new DirectionEntry(thesis.Instrument, thesis.Id, thesis.Version, thesis.OwnerId, SideOf(thesis), thesis.ExpiresAt, Killed: false, decision.Hidden, decision.Generation),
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
