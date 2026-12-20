// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using Quorix.Markets;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// The server's claim-deadline contract for the markets Quorix runs (<c>NYSE</c>, <c>NASDAQ</c>, <c>CRYPTO</c>),
/// built from the same <c>Quorix.Markets</c> resolvers the API registers: a claim's <c>by</c> date maps to the
/// market's deadline instant, which must fall after the entry close of a thesis accepted now.
/// </summary>
/// <remarks>
/// The entry close is taken for acceptance <see cref="AcceptanceMargin"/> after planning, so a plan made just
/// before a close does not keep a claim the server would refuse once the request lands after it.
/// </remarks>
public sealed class MarketDeadlines
{
    /// <summary>How much later than the plan a write may be accepted and still keep every planned claim.</summary>
    public static readonly TimeSpan AcceptanceMargin = TimeSpan.FromMinutes(15);

    private static readonly MarketRegistry Registry = new(
    [
        new UsEquityResolver(UsEquityResolver.Nyse, priceSource: null),
        new UsEquityResolver(UsEquityResolver.Nasdaq, priceSource: null),
        new CryptoSpotResolver(priceSource: null),
    ]);

    private readonly IMarketResolver _resolver;

    private MarketDeadlines(IMarketResolver resolver, DateTimeOffset entryClose)
    {
        _resolver = resolver;
        EntryClose = entryClose;
    }

    /// <summary>The close a thesis accepted now takes its entry price from; a claim must resolve strictly after it.</summary>
    public DateTimeOffset EntryClose { get; }

    /// <summary>
    /// The last moment a write planned with this calendar may be sent: from then on a write may be accepted after
    /// <see cref="EntryClose"/>, so the server would take the next close and the planned claims' checks no longer hold.
    /// </summary>
    public DateTimeOffset SendBy => EntryClose - AcceptanceMargin;

    /// <summary>The market codes Quorix runs.</summary>
    public static IReadOnlyCollection<string> Codes => Registry.Codes;

    /// <summary>The calendar of <paramref name="market"/> as of <paramref name="now"/>, or why there is none.</summary>
    public static bool TryCreate(string market, DateTimeOffset now, [NotNullWhen(true)] out MarketDeadlines? deadlines, [NotNullWhen(false)] out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(market);
        deadlines = null;
        if (!Registry.TryGet(market, out IMarketResolver? resolver))
        {
            refusal = $"Quorix has no market {market}; use one of {string.Join(", ", Registry.Codes)}.";
            return false;
        }

        try
        {
            deadlines = new MarketDeadlines(resolver, resolver.EntryMarkAfter(now + AcceptanceMargin));
            refusal = null;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            refusal = $"The {market} calendar has no close after {Invariant.Minute(now)} UTC; Quorix cannot accept a thesis on it yet.";
            return false;
        }
    }

    /// <summary>The deadline instant of a claim dated <paramref name="by"/>, or null when the calendar does not cover the date.</summary>
    public DateTimeOffset? DeadlineFor(DateOnly by)
    {
        try
        {
            return _resolver.CoversDate(by) ? _resolver.DeadlineFor(by) : null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
