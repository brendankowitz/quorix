// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Reads;
using Quorix.Application.Views;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Markets;

namespace Quorix.Application.Markets;

/// <summary>
/// Works out a claim's verification for readers (Amendment A1, sections 3 and 12): its current level from the recorded
/// resolution, and the level it can reach from the registered sources. The expected level is computed from the sources
/// as they are configured now, so turning a source's flag off shows at once on every claim it covered.
/// </summary>
public sealed class ClaimVerifications(MarketRegistry markets)
{
    /// <summary>
    /// <see cref="VerificationLevel.Official"/> for a text claim (a jury decides it) or one an enabled source covers;
    /// otherwise <see cref="VerificationLevel.Verified"/>, the most other verification can reach.
    /// </summary>
    public VerificationLevel Expected(InstrumentRef instrument, Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return claim.IsText || (markets.TryGet(instrument.Market, out IMarketResolver? resolver) && resolver.OfficialSourceFor(instrument, claim.Metric) is not null)
            ? VerificationLevel.Official
            : VerificationLevel.Verified;
    }

    /// <summary>The claim's verification as of <paramref name="now"/>; <paramref name="resolution"/> is its recorded verdict, if any.</summary>
    public ClaimVerificationView Describe(InstrumentRef instrument, Claim claim, ClaimResolution? resolution, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ClaimVerification verification = resolution?.Verification ?? ClaimVerification.Unverified;
        DataSource? source = DataSource.Find(verification.Attribution);
        bool official = verification.Level == VerificationLevel.Official;
        return new ClaimVerificationView(
            Name(verification.Level),
            Name(verification.Method),
            Name(Expected(instrument, claim)),
            Label(verification, source),
            Awaiting: !official && now >= claim.By,
            official ? resolution!.Observed?.ToString() : null,
            official && verification.ObservedAt is { } observedAt ? ThesisFacts.Date(observedAt) : null,
            official ? verification.SourceRef : null,
            official ? source?.Attribution ?? verification.Attribution : null);
    }

    private static string Label(ClaimVerification verification, DataSource? source) => verification switch
    {
        { Level: VerificationLevel.Official, Method: VerificationMethod.Jury } => "Official · jury",
        { Level: VerificationLevel.Official } => $"Official · {source?.Label ?? verification.Attribution}",
        { Level: VerificationLevel.Verified } => "Verified",
        { Level: VerificationLevel.Peer } => "Peer",
        _ => "Unverified",
    };

    /// <summary>The wire name of a level.</summary>
    public static string Name(VerificationLevel level) => ViewNames.Snake(level);

    /// <summary>The wire name of a method.</summary>
    public static string Name(VerificationMethod method) => ViewNames.Snake(method);
}
