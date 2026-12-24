// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>Facts read off a stored thesis version and its verdicts, shared by the views and the read tools.</summary>
public static class ThesisFacts
{
    /// <summary>Days in the month used to express a horizon in months.</summary>
    private const double DaysPerMonth = 365.25 / 12;

    /// <summary>The direction of <paramref name="action"/>, or null for HOLD and NO_ACTION.</summary>
    public static Direction? DirectionOf(ThesisAction action) => action switch
    {
        ThesisAction.Buy => Direction.Bull,
        ThesisAction.Sell => Direction.Bear,
        _ => null,
    };

    /// <summary>
    /// The thesis's headline claim: its first claim of kind <see cref="ClaimKind.Claim"/>, else its first
    /// claim that is not a kill criterion, else its first claim. Its stated probability is the thesis's.
    /// </summary>
    public static Claim Headline(Thesis thesis)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return thesis.Claims.FirstOrDefault(c => c.Kind == ClaimKind.Claim)
            ?? thesis.Claims.FirstOrDefault(c => c.Kind != ClaimKind.Kill)
            ?? thesis.Claims[0];
    }

    /// <summary>
    /// The claims a list shows a thesis's state by: every claim and signpost, never a kill criterion, whose
    /// verdict closes the thesis. Lists' statuses and their verdict counts both use these and agree. Track
    /// records do not: kill criteria are scored like any other claim (<see cref="ResolutionTally"/>).
    /// </summary>
    public static IEnumerable<Claim> JudgedClaims(Thesis thesis)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return thesis.Claims.Where(c => c.Kind != ClaimKind.Kill);
    }

    /// <summary>
    /// <see cref="JudgedClaims"/> with the short key each has within its version on every page: <c>c1</c>, <c>c2</c> for
    /// claims and <c>s1</c>, <c>s2</c> for signposts, each numbered in the author's order.
    /// </summary>
    public static IEnumerable<(string Key, Claim Claim)> KeyedClaims(Thesis thesis)
    {
        int claims = 0, signposts = 0;
        foreach (Claim claim in JudgedClaims(thesis))
        {
            int number = claim.Kind == ClaimKind.Signpost ? ++signposts : ++claims;
            yield return (string.Create(CultureInfo.InvariantCulture, $"{(claim.Kind == ClaimKind.Signpost ? 's' : 'c')}{number}"), claim);
        }
    }

    /// <summary>
    /// The change from <paramref name="fromMicros"/> to <paramref name="toMicros"/> in basis points, rounded
    /// half away from zero; null when the base is not positive or the result is outside the range of an
    /// <see cref="int"/>, so an extreme but valid price pair is "unavailable" rather than a failed page. The
    /// arithmetic is decimal throughout, so the subtraction of two longs cannot overflow.
    /// </summary>
    public static int? ChangeBps(long fromMicros, long toMicros)
    {
        if (fromMicros <= 0)
        {
            return null;
        }

        decimal bps = Math.Round(((decimal)toMicros - fromMicros) * 10_000m / fromMicros, MidpointRounding.AwayFromZero);
        return bps is >= int.MinValue and <= int.MaxValue ? (int)bps : null;
    }

    /// <summary>The horizon in whole months, at least one.</summary>
    public static int HorizonMonths(Thesis thesis)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return Math.Max(1, (int)Math.Round(thesis.HorizonDays / DaysPerMonth, MidpointRounding.AwayFromZero));
    }

    /// <summary>True when a kill criterion of the version has a supported verdict.</summary>
    public static bool IsKilled(Thesis thesis, IReadOnlyList<ClaimResolution> resolutions)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        ArgumentNullException.ThrowIfNull(resolutions);
        HashSet<Domain.Identifiers.QxId> kills = [.. thesis.KillCriteria.Select(c => c.Id)];
        return resolutions.Any(r => r.Verdict == Verdict.Supported && kills.Contains(r.ClaimId));
    }

    /// <summary>Open until it expires, its author closes it or a kill criterion is met. <paramref name="now"/> may be a past instant.</summary>
    public static bool IsOpen(Thesis thesis, IReadOnlyList<ClaimResolution> resolutions, DateTimeOffset now) =>
        now < thesis.ExpiresAt && !(thesis.ClosedAt <= now) && !IsKilled(thesis, resolutions);

    /// <summary>
    /// The thesis's state for lists: <c>open</c> before expiry, a close or a kill; then <c>resolved</c> once every
    /// claim has a verdict, and <c>closed</c> while any is still pending (expiry, the author or a kill closes a thesis
    /// without deciding its claims). Kill criteria are not claims and never hold a thesis open.
    /// </summary>
    public static string ListStatus(Thesis thesis, IReadOnlyList<ClaimResolution> resolutions, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return IsOpen(thesis, resolutions, now) ? "open"
            : JudgedClaims(thesis).Any(c => VerdictOf(c, resolutions) == Verdict.Pending) ? "closed"
            : "resolved";
    }

    /// <summary>The verdict recorded for a claim, pending when none is.</summary>
    public static Verdict VerdictOf(Claim claim, IReadOnlyList<ClaimResolution> resolutions) =>
        resolutions.FirstOrDefault(r => r.ClaimId == claim.Id)?.Verdict ?? Verdict.Pending;

    /// <summary>
    /// The calendar date a claim's deadline refers to. Round-the-clock markets store "by D" as the mark at
    /// 00:00 UTC on D + 1, and daily-close markets store a session close, which is never midnight UTC; so a
    /// midnight deadline is shown as the day before.
    /// </summary>
    public static DateOnly DeadlineDate(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        DateTime utc = claim.By.UtcDateTime;
        DateOnly date = DateOnly.FromDateTime(utc);
        return utc.TimeOfDay == TimeSpan.Zero ? date.AddDays(-1) : date;
    }

    /// <summary>
    /// Platform text for a claim, rendered from its structured fields ("Close above 72.4 at any close by
    /// 2026-12-18"). Text claims (decided by a jury) have no structure; their agent-written text is returned
    /// by the caller as untrusted text instead.
    /// </summary>
    public static string Describe(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        if (claim.IsText || claim.Op is not { } op || claim.Target is not { } target)
        {
            return $"Judged by a jury by {Date(DeadlineDate(claim))}";
        }

        string comparison = op switch
        {
            ComparisonOp.Gt => "above",
            ComparisonOp.Ge => "at or above",
            ComparisonOp.Lt => "below",
            ComparisonOp.Le => "at or below",
            _ => "equal to",
        };
        string value = target.ToDecimal().ToString("0.######", CultureInfo.InvariantCulture);
        string percent = (target.ToDecimal() * 100).ToString("0.####", CultureInfo.InvariantCulture) + "%";
        string subject = claim.Metric switch
        {
            ClaimMetrics.Price => $"Close {comparison} {value}",
            ClaimMetrics.Return => $"Return since entry {comparison} {percent}",
            ClaimMetrics.ExcessReturn => $"Return over the benchmark {comparison} {percent}",
            _ => $"{claim.Metric} {comparison} {value}",
        };
        string when = claim.Metric switch
        {
            ClaimMetrics.Price or ClaimMetrics.Return or ClaimMetrics.ExcessReturn => claim.Test == ClaimTest.Touch ? "at any close by" : "at the last close by",
            // A fundamentals metric: judged on the latest fiscal year ending by the date (a touch test is never judged).
            _ => "for the latest fiscal year ending by",
        };
        return $"{subject} {when} {Date(DeadlineDate(claim))}";
    }

    /// <summary>An ISO-8601 calendar date.</summary>
    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The UTC calendar date of an instant, ISO-8601.</summary>
    public static string Date(DateTimeOffset at) => Date(DateOnly.FromDateTime(at.UtcDateTime));

    /// <summary>When the retrospective is due unless a kill made it owed: the author's close, or else the expiry, plus the 14-day grace (INV-14).</summary>
    public static DateTimeOffset RetrospectiveDueBy(Thesis thesis)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return (thesis.ClosedAt ?? thesis.ExpiresAt) + RetrospectiveDue.GracePeriod;
    }
}
