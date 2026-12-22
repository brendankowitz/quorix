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
    /// How many days before today the job reads the schedule. A claim the job could not decide moves to tomorrow, so
    /// only claims a stopped job left behind sit in earlier days; a job down for longer than this strands them until an
    /// operator runs it with a longer look-back (<c>Verification:Resolution:LookbackDays</c>). Each day is one
    /// partition read per market, so a month costs little on an hourly schedule.
    /// </summary>
    public int LookbackDays { get; init => field = Positive(value); } = 31;

    /// <summary>How long after its deadline a claim whose source has not published is still checked daily (A1: 365).</summary>
    public int LateCheckDays { get; init => field = Positive(value); } = 365;

    /// <summary>How long after its deadline a claim no source covers stays open for other verification (A1: 90).</summary>
    public int WindowDays { get; init => field = Positive(value); } = 90;

    private static int Positive(int value) =>
        value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Resolution windows are whole days greater than zero.");
}
