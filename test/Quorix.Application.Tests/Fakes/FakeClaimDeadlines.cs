// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using Quorix.Application.Markets;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Fakes;

/// <summary>
/// A 24/7-style calendar: a claim dated D resolves at (D + 1) 00:00 UTC; the entry mark is the next
/// 00:00 UTC after acceptance. Dates after <see cref="CoverageTo"/> and unknown markets are refused.
/// </summary>
internal sealed class FakeClaimDeadlines : IClaimDeadlines
{
    public DateOnly CoverageTo { get; set; } = new(2030, 12, 31);

    public HashSet<string> Markets { get; } = ["NYSE", "CRYPTO"];

    public bool TryGetDeadline(InstrumentRef instrument, DateOnly claimDate, string? metric, out DateTimeOffset deadline, [NotNullWhen(false)] out string? refusal)
    {
        deadline = default;
        if (!Markets.Contains(instrument.Market))
        {
            refusal = $"Market {instrument.Market} is not supported.";
            return false;
        }

        if (claimDate > CoverageTo)
        {
            refusal = $"The {instrument.Market} calendar covers dates up to {CoverageTo:yyyy-MM-dd}.";
            return false;
        }

        deadline = new DateTimeOffset(claimDate.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        refusal = null;
        return true;
    }

    public HashSet<string> Metrics { get; } = ["price", "return", "excess_return", "text"];

    public bool TryCheckMetric(InstrumentRef instrument, string metric, [NotNullWhen(false)] out string? refusal)
    {
        refusal = Metrics.Contains(metric) ? null : $"The {instrument.Market} market cannot resolve that metric for this instrument.";
        return refusal is null;
    }

    public bool TryGetEntryMark(InstrumentRef instrument, DateTimeOffset acceptedAt, out DateTimeOffset entryMark, [NotNullWhen(false)] out string? refusal)
    {
        entryMark = default;
        if (!Markets.Contains(instrument.Market))
        {
            refusal = $"Market {instrument.Market} is not supported.";
            return false;
        }

        entryMark = new DateTimeOffset(DateOnly.FromDateTime(acceptedAt.UtcDateTime).AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        refusal = null;
        return true;
    }
}
