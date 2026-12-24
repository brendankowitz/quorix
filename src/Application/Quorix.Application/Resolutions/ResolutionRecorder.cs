// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Attestations;
using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Application.Verifiers;
using Quorix.Application.Visibility;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Quorix.Scoring.Claims;

namespace Quorix.Application.Resolutions;

/// <summary>
/// Records a claim's final verdict and brings the projections that count it in line: the author's track record, the
/// author's record on the instrument (and the instrument's, while the author is shown), and the thesis's direction
/// entry (a supported kill criterion closes the thesis). An official verdict closes the claim to attestations before it is
/// stored, and then has them scored (<see cref="AttestationLedger.CloseAsync"/>) and ends the claim's verification by
/// trusted verifiers (<see cref="VerifierLedger.CloseAsync"/>). Every step is idempotent, so the resolver's at-least-once
/// delivery, a replay after a crash part way, or the rebuild job (<see cref="ApplyAsync"/>) counts each verdict exactly
/// once: the stores keep one contribution row per claim in the same transaction as the counts, and apply only the
/// difference from the contribution stored.
/// </summary>
public sealed class ResolutionRecorder(IThesisStore theses, ITrackRecordStore trackRecords, ListingReconciler listings, StandingReader standing, AttestationLedger attestations, VerifierLedger verifiers)
{
    /// <summary>
    /// Records <paramref name="resolution"/> (the first verdict stored for a claim at its level is final) and applies the
    /// claim's verdict, which is the official one when there is one. Returns true when this call stored it.
    /// </summary>
    /// <exception cref="ArgumentException">The verdict is pending, or the thesis version is not stored.</exception>
    public async Task<bool> RecordAsync(ClaimResolution resolution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolution);

        // The claim is closed first, so that no report is accepted once the verdict is stored. Before that the verdict is
        // kept: after a crash in between, the resolver, which still has the claim on its schedule, finishes with it whatever
        // has become of the source, so no claim stays closed without a verdict.
        bool? reported = null;
        if (AttestationLedger.IsOfficial(resolution))
        {
            resolution = await theses.ChooseResolutionAsync(resolution, cancellationToken);
            reported = await attestations.RefuseNewAsync(resolution, cancellationToken);
        }

        bool recorded = await theses.TryRecordResolutionAsync(resolution, cancellationToken);

        // Apply the claim's verdict as stored, not this call's, so a race of two resolvers counts one verdict.
        ClaimResolution kept = await StoredAsync(resolution, cancellationToken);
        await ApplyStoredAsync(kept, reported, cancellationToken);

        // An official verdict stored while the verifiers' was being applied may have been counted first and then
        // replaced by it, so it is applied again. An official verdict is final and needs no second look.
        if (kept.Verification.Level != VerificationLevel.Official
            && await StoredAsync(resolution, cancellationToken) is var now
            && now != kept)
        {
            await ApplyAsync(now, cancellationToken);
        }

        return recorded;
    }

    private async Task<ClaimResolution> StoredAsync(ClaimResolution resolution, CancellationToken cancellationToken) =>
        await theses.GetResolutionAsync(resolution.Thesis, resolution.ClaimId, cancellationToken)
            ?? throw new InvalidOperationException($"The verdict on claim {resolution.ClaimId} of {resolution.Thesis} was recorded but cannot be read.");

    /// <summary>
    /// Applies a stored final verdict to the track records, then reconciles the thesis's latest version (its direction
    /// entry and the author's inclusion on the instrument) and closes the claim to other verification. Safe to repeat.
    /// </summary>
    /// <exception cref="ArgumentException">The thesis version or the claim is not stored.</exception>
    public Task ApplyAsync(ClaimResolution kept, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kept);
        return ApplyStoredAsync(kept, null, cancellationToken);
    }

    // `reported` is what closing the claim told in this same call: whether it has reports to score. Null when this call has
    // not closed it; it is closed here then.
    private async Task ApplyStoredAsync(ClaimResolution kept, bool? reported, CancellationToken cancellationToken)
    {
        await ApplyCountsAsync(kept, cancellationToken);
        if (reported is null)
        {
            await attestations.CloseAsync(kept, cancellationToken);
        }
        else if (reported.Value)
        {
            await attestations.OweScoresAsync(kept.ClaimId, cancellationToken);
        }

        await verifiers.CloseAsync(kept, cancellationToken);
        if (kept.Verdict != Verdict.Pending && await theses.GetAsync(kept.Thesis.Id, null, cancellationToken) is { } latest)
        {
            await listings.ReconcileAsync(latest, cancellationToken);
        }
    }

    /// <summary>
    /// Applies a stored final verdict to the track records only, as <see cref="ApplyAsync"/> does, for callers that
    /// apply every verdict of a thesis and reconcile it once (the rebuild job). Safe to repeat; a pending verdict, or one
    /// at a verification level that is not scored, is ignored.
    /// </summary>
    /// <exception cref="ArgumentException">The thesis version or the claim is not stored.</exception>
    public async Task ApplyCountsAsync(ClaimResolution kept, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kept);
        // Only a scored verification level counts (A1 section 8): an unscored verdict leaves the track records alone.
        if (kept.Verdict == Verdict.Pending || !kept.Verification.IsScored)
        {
            return;
        }

        Thesis version = await theses.GetAsync(kept.Thesis.Id, kept.Thesis.Version, cancellationToken)
            ?? throw new ArgumentException($"Thesis version {kept.Thesis} is not stored.", nameof(kept));
        Claim claim = version.Claims.FirstOrDefault(c => c.Id == kept.ClaimId)
            ?? throw new ArgumentException($"Claim {kept.ClaimId} is not part of {kept.Thesis}.", nameof(kept));
        // A claim counts at its scoring weight: a tenth for a trivial claim (stated above 95% or below 5%), so near
        // certainties cannot farm a record (INV-7), and 0.7 of that when trusted verifiers settled it. This is the only place contributions are built, so the resolver and
        // the rebuild job agree; a later verdict that changes the contribution replaces the stored one exactly.
        ClaimContribution contribution = ContributionOf(kept.Verdict, claim.Probability, kept.Verification.Level);
        await trackRecords.ApplyToAgentAsync(version.AgentId, kept.Thesis, kept.ClaimId, contribution, cancellationToken);

        // The verdict lands in the instrument's tally under the author's visibility decision as read now; the store keeps
        // a newer decision already applied, and the reconciliation that follows (ApplyAsync's, or the rebuild job's)
        // re-reads the standing until it holds still.
        standing.Invalidate(version.AgentId);
        AgentStanding? author = await standing.GetAsync(version.AgentId, cancellationToken);
        await trackRecords.ApplyToInstrumentAsync(
            version.Instrument, version.AgentId, kept.Thesis, kept.ClaimId, contribution, ReadVisibility.IsHiddenAuthor(author), author?.Generation ?? 0, cancellationToken);
    }

    /// <summary>
    /// What a final verdict at <paramref name="level"/> on a claim stated at <paramref name="probability"/> adds to a
    /// tally: the weights of both (<see cref="ClaimScores"/>), multiplied, in thousandths.
    /// </summary>
    public static ClaimContribution ContributionOf(Verdict verdict, Probability probability, VerificationLevel level) =>
        new(verdict, probability, (int)Math.Round(ClaimScores.Weight(probability) * ClaimScores.Weight(level) * ClaimContribution.FullWeight, MidpointRounding.AwayFromZero));
}
