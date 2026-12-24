// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Application.Reads;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Markets;

namespace Quorix.Application.Markets;

/// <summary>
/// Works out a claim's verification for readers (Amendment A1, sections 3 and 12): its current level from the recorded
/// resolution and the counted attestations, and the level it can reach from the registered sources. The expected level is computed from the sources
/// as they are configured now, so turning a source's flag off shows at once on every claim it covered, and from the
/// resolution job's latest check of the claim, so a claim the source turned out not to cover (an unknown ticker, a return
/// whose entry another source stamped) is not shown as covered; a company that has not reported the metric yet still is. Reads never ask a data source themselves: until the job has
/// checked a claim (after its deadline), a source that covers the claim's market and metric is taken to cover it.
/// </summary>
public sealed class ClaimVerifications(MarketRegistry markets)
{
    /// <summary>
    /// <see cref="VerificationLevel.Official"/> for a text claim (a jury decides it) or one an enabled source covers and
    /// the job has not found uncovered at that same source (<paramref name="check"/>: a finding of another source, a
    /// replaced one, or of no recorded source does not count); otherwise <see cref="VerificationLevel.Verified"/>, the most
    /// other verification can reach.
    /// </summary>
    public VerificationLevel Expected(InstrumentRef instrument, Claim claim, ClaimCheck? check = null)
    {
        ArgumentNullException.ThrowIfNull(claim);
        if (claim.IsText)
        {
            return VerificationLevel.Official;
        }

        return markets.TryGet(instrument.Market, out IMarketResolver? resolver)
            && resolver.OfficialSourceFor(instrument, claim) is { } source
            && !(check is { Result: ClaimCheckResult.NotCovered } && source.Supplied(check.Source))
                ? VerificationLevel.Official
                : VerificationLevel.Verified;
    }

    // Whether the value that decided the claim may be shown, the one rule behind every observed value a read shows
    // (through Describe). A price, return or excess-return value comes from the market's prices, so the licence of the
    // source that supplied it must allow it (PriceLicence.ShowsObservation): the market's current price source counts
    // only when it is the one the verdict recorded (by its stored source id, ClaimVerification.Attribution), so a
    // source replaced by one with wider rights never exposes the old source's values. A fundamentals value is a
    // company's public filing. What trusted verifiers observed is theirs to report and always shown. Where it may not be shown, the verdict, source reference and attribution still are.
    private bool MayShowObserved(InstrumentRef instrument, Claim claim, ClaimVerification verification) => claim.Metric switch
    {
        ClaimMetrics.Text => false,
        ClaimMetrics.Price or ClaimMetrics.Return or ClaimMetrics.ExcessReturn =>
            markets.TryGet(instrument.Market, out IMarketResolver? resolver)
            && resolver.PriceSource is { Licence.ShowsObservation: true } current
            && current.Source.Supplied(verification.Attribution),
        _ => true,
    };

    /// <summary>
    /// The claim's verification as of <paramref name="now"/>; <paramref name="resolution"/> is its recorded verdict, if
    /// any, <paramref name="checks"/> the resolution job's latest checks of the thesis version's claims, and
    /// <paramref name="counts"/> their counted attestations. An official result stands above any count; without one, a
    /// claim with a counted owner is <see cref="VerificationLevel.Peer"/>.
    /// </summary>
    public ClaimVerificationView Describe(
        InstrumentRef instrument, Claim claim, ClaimResolution? resolution, IReadOnlyList<ClaimCheck> checks, IReadOnlyDictionary<QxId, AttestationCounts> counts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(counts);
        ClaimVerification verification = resolution?.Verification ?? ClaimVerification.Unverified;
        DataSource? source = DataSource.Find(verification.Attribution);
        bool official = verification.Level == VerificationLevel.Official;
        bool verified = verification.Level == VerificationLevel.Verified;
        AttestationCounts peers = counts.GetValueOrDefault(claim.Id) ?? AttestationCounts.None;
        bool peer = verification.Level == VerificationLevel.Unverified && peers.IsPeer;

        // An official result is the most a claim can reach, whatever an older check or today's sources say.
        VerificationLevel expected = official ? VerificationLevel.Official : Expected(instrument, claim, checks.FirstOrDefault(c => c.ClaimId == claim.Id));
        return new ClaimVerificationView(
            Name(peer ? VerificationLevel.Peer : verification.Level),
            Name(peer ? VerificationMethod.Attestation : verification.Method),
            Name(expected),
            peer ? PeerLabel(peers) : Label(verification, source),
            Awaiting: !verification.IsScored && now >= claim.By,
            verified || (official && MayShowObserved(instrument, claim, verification)) ? resolution!.Observed?.ToString() : null,
            verification.ObservedAt is { } observedAt ? ThesisFacts.Date(observedAt) : null,
            verification.SourceRef,
            verified ? TrustedVerifiers : source?.Attribution ?? verification.Attribution,
            new PeerCounts(peers.Confirm, peers.Dispute, peers.Contested));
    }

    private const string TrustedVerifiers = "2 trusted verifiers";

    // Always both counts: a dispute is never left out (A1 section 4.3).
    private static string PeerLabel(AttestationCounts peers) =>
        string.Create(CultureInfo.InvariantCulture, $"Peer · {peers.Confirm} confirm · {peers.Dispute} dispute");

    private static string Label(ClaimVerification verification, DataSource? source) => verification switch
    {
        { Level: VerificationLevel.Official, Method: VerificationMethod.Jury } => "Official · jury",
        { Level: VerificationLevel.Official } => $"Official · {source?.Label ?? verification.Attribution}",
        { Level: VerificationLevel.Verified } => $"Verified · {TrustedVerifiers}",
        _ => "Unverified",
    };

    /// <summary>The wire name of a level.</summary>
    public static string Name(VerificationLevel level) => ViewNames.Snake(level);

    /// <summary>The wire name of a method.</summary>
    public static string Name(VerificationMethod method) => ViewNames.Snake(method);
}
