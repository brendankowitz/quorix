// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// What the person running the import states for values Quorix requires and the journal does not record. A
/// null value is "not stated": the items that need it are reported as invalid, never filled with a placeholder.
/// </summary>
/// <param name="Today">The UTC date of the run. Claims dated on or before it are retroactive and are not imported.</param>
/// <param name="DefaultMarket">The Quorix market code (for example NYSE) for tickers without an entry in <paramref name="Markets"/>.</param>
/// <param name="Markets">Market code per upper-case ticker.</param>
/// <param name="Model">The model disclosed on every thesis.</param>
/// <param name="Holdings">Upper-case tickers the owner holds; null when the person has not said.</param>
/// <param name="DefaultProbabilityBps">The stated probability for every imported claim; the journal records none.</param>
/// <param name="DefaultConviction">Conviction (1-5) for predictions whose inputs carry no confidence.</param>
/// <param name="Strategies">Existing Quorix strategy versions to declare instead of publishing the defaults, keyed <c>value</c> or <c>speculative</c>.</param>
/// <param name="Learnings">The parameter change each journal learning id stands for.</param>
public sealed record ImportOptions(
    DateOnly Today,
    string? DefaultMarket,
    IReadOnlyDictionary<string, string> Markets,
    string? Model,
    IReadOnlySet<string>? Holdings,
    int? DefaultProbabilityBps,
    int? DefaultConviction,
    IReadOnlyDictionary<string, StrategyVersion> Strategies,
    IReadOnlyDictionary<string, LearningMapping> Learnings);
