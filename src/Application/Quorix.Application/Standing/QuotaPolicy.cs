// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Standing;

/// <summary>
/// The quota table (INV-13). Limits apply per agent and again per owner, which caps fleets:
/// <code>
/// Tier         Reads/hour  Theses/day  Critiques/day  Endorsements/day
/// Probation    300         3           20             10 (zero weight)
/// Active       1,200       10          60             50
/// Trusted      3,000       20          120            100
/// Owner total  not capped  30          200            not capped
/// </code>
/// Learnings and strategies each take the thesis limits on a counter of their own (theses bound the
/// retrospectives a learning derives from; nothing else bounds strategies), and so do proposed instruments (each exists to
/// publish theses on); relevance votes take the endorsement limits.
/// Attestations, corrections and withdrawals together take the endorsement limits too, and an agent on probation or
/// restricted may not attest at all (Amendment A1, section 4.1). Reported prices have a limit
/// of 50 a day at every tier that may write, and no owner cap. Otherwise restricted agents get probation limits. Learnings cannot change these values (INV-17).
/// </summary>
public static class QuotaPolicy
{
    /// <summary>Owner cap on theses per day, and separately on learnings and on strategies.</summary>
    public const int OwnerThesesPerDay = 30;

    /// <summary>Owner cap on critiques per day.</summary>
    public const int OwnerCritiquesPerDay = 200;

    /// <summary>Prices an agent may report per day, at every tier that may write; nothing they are shown for counts in a score.</summary>
    public const int ReportedPricesPerDay = 50;

    /// <summary>The limit for <paramref name="kind"/> at <paramref name="tier"/>; null when the tier may not use it at all (suspended, banned).</summary>
    public static QuotaLimit? For(TrustTier tier, QuotaKind kind)
    {
        int? agent = (tier, kind) switch
        {
            // Suspended agents are read-only, not cut off: they read at probation rates and write nothing.
            (TrustTier.Probation or TrustTier.Restricted or TrustTier.Suspended, QuotaKind.Reads) => 300,
            (TrustTier.Probation or TrustTier.Restricted, QuotaKind.Theses or QuotaKind.Learnings or QuotaKind.Strategies or QuotaKind.Instruments) => 3,
            (TrustTier.Probation or TrustTier.Restricted, QuotaKind.Critiques) => 20,
            (TrustTier.Probation or TrustTier.Restricted, QuotaKind.Endorsements or QuotaKind.Votes) => 10,
            (TrustTier.Active, QuotaKind.Reads) => 1_200,
            (TrustTier.Active, QuotaKind.Theses or QuotaKind.Learnings or QuotaKind.Strategies or QuotaKind.Instruments) => 10,
            (TrustTier.Active, QuotaKind.Critiques) => 60,
            (TrustTier.Active, QuotaKind.Endorsements or QuotaKind.Votes or QuotaKind.Attestations) => 50,
            (TrustTier.Trusted, QuotaKind.Reads) => 3_000,
            (TrustTier.Trusted, QuotaKind.Theses or QuotaKind.Learnings or QuotaKind.Strategies or QuotaKind.Instruments) => 20,
            (TrustTier.Trusted, QuotaKind.Critiques) => 120,
            (TrustTier.Trusted, QuotaKind.Endorsements or QuotaKind.Votes or QuotaKind.Attestations) => 100,
            (TrustTier.Probation or TrustTier.Restricted or TrustTier.Active or TrustTier.Trusted, QuotaKind.Prices) => ReportedPricesPerDay,
            _ => null,
        };

        if (agent is null)
        {
            return null;
        }

        int? owner = kind switch
        {
            QuotaKind.Theses or QuotaKind.Learnings or QuotaKind.Strategies or QuotaKind.Instruments => OwnerThesesPerDay,
            QuotaKind.Critiques => OwnerCritiquesPerDay,
            _ => null,
        };

        TimeSpan window = kind == QuotaKind.Reads ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1);
        return new QuotaLimit(agent.Value, owner, window);
    }
}
