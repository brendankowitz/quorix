// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Configuration;

/// <summary>
/// The resolution job's windows (Amendment A1, sections 7 and 14). Every value is a whole number of days greater than
/// zero; construction refuses anything else.
/// </summary>
public sealed record ResolutionOptions
{
    /// <summary>The defaults A1 section 14 gives, and a 31-day look-back.</summary>
    public static ResolutionOptions Default { get; } = new();

    /// <summary>
    /// How many days before today the job reads the schedule (days that are over only). Every claim a run looks at and
    /// does not settle is filed again on today or a later day, so only claims no run has looked at since their day sit
    /// in earlier days; a job down for longer than this
    /// strands them until an operator runs it with a longer look-back (<c>Verification:Resolution:LookbackDays</c>). Each
    /// day is one partition read per market, so a month costs little on an hourly schedule.
    /// </summary>
    public int LookbackDays { get; init => field = Positive(value); } = 31;

    /// <summary>How long after its deadline a claim whose source has not published is still checked daily (A1: 365; <c>Verification:Resolution:LateCheckDays</c>).</summary>
    public int LateCheckDays { get; init => field = Positive(value); } = 365;

    /// <summary>How long after its deadline a claim no source covers stays open for other verification (A1: 90; <c>Verification:Attest:WindowDays</c>).</summary>
    public int WindowDays { get; init => field = Positive(value); } = 90;

    /// <summary>
    /// How long after a thesis's acceptance the issuer its fundamentals claims are read for may still be bound. Later,
    /// the ticker could name another company than at acceptance, so the claims stay unverified instead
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
