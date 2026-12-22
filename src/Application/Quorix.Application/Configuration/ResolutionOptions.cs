// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Configuration;

/// <summary>
/// The resolution job's windows (Amendment A1, sections 7 and 14). Every value is a whole number of days greater than
/// zero; construction refuses anything else.
/// </summary>
public sealed record ResolutionOptions
{
    /// <summary>The defaults A1 section 14 gives.</summary>
    public static ResolutionOptions Default { get; } = new();

    /// <summary>
    /// How long after its deadline the resolver keeps checking a claim (A1 section 7: 365;
    /// <c>Verification:Resolution:LateCheckDays</c>): daily while its source has not published, every
    /// <c>ResolveDueClaimsHandler.UncoveredRecheckDays</c> while no source covers it (a resolver added later still settles
    /// it). A1's 90-day attestation window (<c>Verification:Attest:WindowDays</c>) belongs to attestations, not here.
    /// </summary>
    public int LateCheckDays { get; init => field = Positive(value); } = 365;

    /// <summary>
    /// How many whole UTC days after a thesis's acceptance day the issuer its fundamentals claims are read for may still
    /// be bound (one look a day). Later, the ticker could name another company than at acceptance, so the claims stay
    /// unverified instead. The window guards only against a reassigned ticker, so it is counted in whole days, not from
    /// the acceptance time: accepted at noon, it closes at midnight UTC, not at noon
    /// (<c>Verification:Resolution:IssuerBindDays</c>).
    /// </summary>
    public int IssuerBindDays { get; init => field = Positive(value); } = 7;

    /// <summary>
    /// The longest one execution of the resolution job may run before the platform stops it: the job's replica timeout
    /// (<c>Verification:Resolution:TimeoutSeconds</c>, set from the same value in infra/main.bicep).
    /// </summary>
    public TimeSpan JobTimeout
    {
        get;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The job's timeout is greater than zero.");
    } = TimeSpan.FromSeconds(1800);

    /// <summary>
    /// How long a run starts work on new claims: three quarters of <see cref="JobTimeout"/>. A claim's work is a few
    /// source requests under a 60-second client time-out each and a few writes, so the quarter left lets the last claim
    /// finish and be stored before the platform stops the execution; the next run goes on from there.
    /// </summary>
    public TimeSpan WorkTime => JobTimeout * 0.75;

    /// <summary>
    /// How long the maintenance lease a run holds lasts unless renewed: longer than <see cref="JobTimeout"/>, so neither
    /// another run nor the aggregates rebuild takes it over while this run can still write.
    /// </summary>
    public TimeSpan LeaseDuration => JobTimeout + Features.Jobs.RebuildLimits.LeaseMargin;

    private static int Positive(int value) =>
        value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Resolution windows are whole days greater than zero.");
}
