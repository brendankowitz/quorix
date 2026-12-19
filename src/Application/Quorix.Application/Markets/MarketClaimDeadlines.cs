// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.Application.Markets;

/// <summary>
/// <see cref="IClaimDeadlines"/> over the <see cref="MarketRegistry"/>: <c>CoversDate</c> then
/// <c>DeadlineFor</c> for claim dates, <c>EntryMarkAfter</c> for the entry close and
/// <c>SupportsMetric</c> for metrics. Resolver exceptions become refusals; nothing here throws for bad input.
/// </summary>
public sealed class MarketClaimDeadlines(MarketRegistry registry) : IClaimDeadlines
{
    public bool TryGetDeadline(InstrumentRef instrument, DateOnly claimDate, out DateTimeOffset deadline, [NotNullWhen(false)] out string? refusal)
    {
        deadline = default;
        if (!TryResolver(instrument, out IMarketResolver? resolver, out refusal))
        {
            return false;
        }

        try
        {
            if (!resolver.CoversDate(claimDate))
            {
                refusal = CoverageRefusal(resolver, claimDate);
                return false;
            }

            deadline = resolver.DeadlineFor(claimDate);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            refusal = $"The {resolver.Code} calendar cannot resolve {claimDate:yyyy-MM-dd}; choose another date.";
            return false;
        }
    }

    public bool TryGetEntryMark(InstrumentRef instrument, DateTimeOffset acceptedAt, out DateTimeOffset entryMark, [NotNullWhen(false)] out string? refusal)
    {
        entryMark = default;
        if (!TryResolver(instrument, out IMarketResolver? resolver, out refusal))
        {
            return false;
        }

        try
        {
            entryMark = resolver.EntryMarkAfter(acceptedAt);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            refusal = $"The {resolver.Code} calendar has no close after now in its data; try again once the calendar is extended.";
            return false;
        }
    }

    public bool TryCheckMetric(InstrumentRef instrument, string metric, [NotNullWhen(false)] out string? refusal)
    {
        if (!TryResolver(instrument, out IMarketResolver? resolver, out refusal))
        {
            return false;
        }

        try
        {
            if (resolver.SupportsMetric(instrument, metric))
            {
                return true;
            }
        }
        catch (ArgumentException)
        {
        }

        refusal = $"The {resolver.Code} market cannot resolve the metric '{metric}' for {instrument}; use price, return, excess_return or text.";
        return false;
    }

    private static string CoverageRefusal(IMarketResolver resolver, DateOnly claimDate) => resolver.Calendar switch
    {
        { CoverageFrom: { } from } when claimDate < from =>
            $"The {resolver.Code} calendar starts on {from:yyyy-MM-dd}; {claimDate:yyyy-MM-dd} is before it, and claims must be dated in the future.",
        { CoverageTo: { } to } when claimDate > to =>
            $"The {resolver.Code} calendar covers dates up to {to:yyyy-MM-dd}; choose a date on or before it.",
        _ => $"The {resolver.Code} calendar does not cover {claimDate:yyyy-MM-dd}; choose another date.",
    };

    private bool TryResolver(InstrumentRef instrument, [NotNullWhen(true)] out IMarketResolver? resolver, [NotNullWhen(false)] out string? refusal)
    {
        if (instrument.Market is not null && registry.TryGet(instrument.Market, out resolver))
        {
            refusal = null;
            return true;
        }

        resolver = null;
        refusal = $"Market {instrument.Market} is not supported; choose one of {string.Join(", ", registry.Codes)}.";
        return false;
    }
}
