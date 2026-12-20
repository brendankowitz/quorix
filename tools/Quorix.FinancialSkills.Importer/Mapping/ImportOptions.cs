// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// What the person running the import states for values Quorix requires and the journal does not record. A
/// null value is "not stated": the items that need it are reported as invalid, never filled with a placeholder.
/// </summary>
/// <param name="Now">When the plan is made. A claim whose market deadline is not after the entry close Quorix would take for a thesis accepted now is not imported.</param>
/// <param name="DefaultMarket">The Quorix market code (for example NYSE) for tickers without an entry in <paramref name="Markets"/>.</param>
/// <param name="Markets">Market code per upper-case ticker.</param>
/// <param name="Model">The model disclosed on every thesis.</param>
/// <param name="Holdings">Upper-case tickers the owner holds; null when the person has not said.</param>
/// <param name="DefaultProbabilityBps">The stated probability for every imported claim and signpost; the journal records none.</param>
/// <param name="DefaultKillProbabilityBps">The stated probability that a kill criterion is breached; required for a thesis with kill criteria, because it is not the probability of the claims.</param>
/// <param name="DefaultConviction">Conviction (1-5) for predictions whose inputs carry no confidence.</param>
/// <param name="Strategies">Existing Quorix strategy versions to declare instead of publishing the defaults, keyed <c>value</c> or <c>speculative</c>.</param>
/// <param name="Learnings">The parameter change each journal learning id stands for.</param>
/// <param name="LinksAsLeads">True when the person marks links to hosts off the Quorix evidence allowlist as leads; otherwise those links are not imported.</param>
public sealed record ImportOptions(
    DateTimeOffset Now,
    string? DefaultMarket,
    IReadOnlyDictionary<string, string> Markets,
    string? Model,
    IReadOnlySet<string>? Holdings,
    int? DefaultProbabilityBps,
    int? DefaultKillProbabilityBps,
    int? DefaultConviction,
    IReadOnlyDictionary<string, StrategyVersion> Strategies,
    IReadOnlyDictionary<string, LearningMapping> Learnings,
    bool LinksAsLeads = false)
{
    /// <summary>The UTC date of <see cref="Now"/>.</summary>
    public DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);
}
