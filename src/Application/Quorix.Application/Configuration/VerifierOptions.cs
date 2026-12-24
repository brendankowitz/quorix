// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;

namespace Quorix.Application.Configuration;

/// <summary>
/// Trusted verifiers' settings (Amendment A1, section 14: <c>Verification:TrustedVerifiers</c> and
/// <c>Verification:Resolution:VerifierFallbackDays</c>). Construction refuses values that make no sense.
/// </summary>
public sealed record VerifierOptions
{
    /// <summary>The defaults A1 section 14 gives.</summary>
    public static VerifierOptions Default { get; } = new();

    /// <summary>Days after its deadline before a covered claim that is still unsettled goes to verifiers too (<c>Verification:Resolution:VerifierFallbackDays</c>).</summary>
    public int FallbackDays { get; init => field = Positive(value); } = 14;

    /// <summary>Hours a verifier has to report (<c>…:ReportHours</c>).</summary>
    public int ReportHours { get; init => field = Positive(value); } = 72;

    /// <summary>Open tasks one verifier may have (<c>…:MaxOpenTasks</c>).</summary>
    public int MaxOpenTasks { get; init => field = Positive(value); } = 20;

    /// <summary>How many days back an owner's publishing in a market rules its verifiers out there (<c>…:OwnerIndependenceDays</c>).</summary>
    public int OwnerIndependenceDays { get; init => field = Positive(value); } = 90;

    /// <summary>How many of the latest scored reports accuracy is judged over; fewer never pause (<c>…:Pause:WindowScored</c>).</summary>
    public int PauseWindowScored { get; init => field = Positive(value); } = 50;

    /// <summary>The least share of them that must be right; 0 turns the check off (<c>…:Pause:MinAccuracy</c>).</summary>
    public decimal PauseMinAccuracy
    {
        get;
        init => field = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "An accuracy is from 0 to 1.");
    } = 0.9m;

    /// <summary>Missed deadlines within <see cref="PauseNoShowDays"/> that pause a verifier; 0 turns the check off (<c>…:Pause:NoShowLimit</c>).</summary>
    public int PauseNoShowLimit
    {
        get;
        init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The limit is not negative.");
    } = 3;

    /// <summary>The days missed deadlines are counted over (<c>…:Pause:NoShowDays</c>).</summary>
    public int PauseNoShowDays { get; init => field = Positive(value); } = 30;

    /// <summary>The options from the host's configuration, read by <paramref name="setting"/>; an absent value keeps its default.</summary>
    /// <exception cref="FormatException">A value is not of its type.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value makes no sense for its setting.</exception>
    public static VerifierOptions Read(Func<string, string?> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        const string Section = "Verification:TrustedVerifiers:";
        return new VerifierOptions
        {
            FallbackDays = Whole("Verification:Resolution:VerifierFallbackDays", Default.FallbackDays),
            ReportHours = Whole(Section + "ReportHours", Default.ReportHours),
            MaxOpenTasks = Whole(Section + "MaxOpenTasks", Default.MaxOpenTasks),
            OwnerIndependenceDays = Whole(Section + "OwnerIndependenceDays", Default.OwnerIndependenceDays),
            PauseWindowScored = Whole(Section + "Pause:WindowScored", Default.PauseWindowScored),
            PauseMinAccuracy = setting(Section + "Pause:MinAccuracy") is { Length: > 0 } share
                ? decimal.Parse(share, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)
                : Default.PauseMinAccuracy,
            PauseNoShowLimit = Whole(Section + "Pause:NoShowLimit", Default.PauseNoShowLimit),
            PauseNoShowDays = Whole(Section + "Pause:NoShowDays", Default.PauseNoShowDays),
        };

        int Whole(string key, int absent) =>
            setting(key) is { Length: > 0 } value ? int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture) : absent;
    }

    private static int Positive(int value) =>
        value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The value is a whole number greater than zero.");
}
