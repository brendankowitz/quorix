// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Nodes;
using Quorix.Domain.Content;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Wire;

using Quorix.FinancialSkills.Importer.Publishing;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// Plans the whole import: a pure function of the journal, the stated options and what earlier runs published.
/// The same inputs always give the same plan, which is what makes re-running safe.
/// </summary>
/// <remarks>
/// Order follows the references and the server's gates: strategies, then retrospectives on theses published by
/// an earlier run (an overdue retrospective blocks new theses until it is posted), then theses, then learnings
/// derived from retrospectives. A thesis published in this run cannot have a retrospective yet: Quorix accepts
/// one only after the thesis expires, a kill criterion is met or the author exits, so those are deferred to a
/// later run. Every ready body is checked against the server's text rules first.
/// </remarks>
public static class JournalMapper
{
    public const string ThesesPath = WriteRoutes.Theses;
    public const string StrategiesPath = WriteRoutes.Strategies;
    public const string RetrospectivesPath = WriteRoutes.Retrospectives;
    public const string LearningsPath = WriteRoutes.Learnings;

    public static string StrategyKey(string family) => "strategy:" + family;

    public static string ThesisKey(string predictionId) => "thesis:" + predictionId;

    public static string RetroKey(string retroStem, string predictionId) => $"retro:{retroStem}:{predictionId}";

    public static string LearningKey(string learningId) => "learning:" + learningId;

    public static ImportPlan Map(ValueJournal journal, ImportOptions options, IReadOnlyDictionary<string, PublishedItem> published)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(published);

        List<ImportWarning> warnings = [.. journal.Warnings];
        List<PlannedWrite> theses = [];
        HashSet<string> families = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (JournalPrediction prediction in journal.Predictions)
        {
            string key = ThesisKey(prediction.Id);
            if (!seen.Add(prediction.Id))
            {
                theses.Add(Invalid($"file:{prediction.File}", WriteKind.Thesis, prediction.File, new ImportWarning(prediction.File, "id", "Another prediction file has the same id; give each record its own id.")));
                continue;
            }

            if (published.TryGetValue(key, out PublishedItem? done))
            {
                theses.Add(Done(key, WriteKind.Thesis, prediction.File, done));
                continue;
            }

            string family = string.Equals(prediction.Kind, "thesis", StringComparison.OrdinalIgnoreCase) ? ThesisMapper.SpeculativeFamily : ThesisMapper.ValueFamily;
            (VersionDto strategy, string? dependsOn) = Strategy(family, options, published);
            ThesisMapper.Result result = ThesisMapper.Map(prediction, journal.Amendments, options, strategy);
            if (result.Request is null)
            {
                theses.Add(new PlannedWrite(key, WriteKind.Thesis, prediction.File, ThesesPath, null, [], [], PlanStatus.Invalid, Summary(result.Errors), result.Warnings, result.Errors));
                continue;
            }

            theses.Add(Checked(new PlannedWrite(key, WriteKind.Thesis, prediction.File, ThesesPath, Body(result.Request), dependsOn is null ? [] : [dependsOn], result.ClaimKeys, PlanStatus.Ready, null, result.Warnings, [], result.SendBy)));
        }

        foreach (JournalAmendment amendment in journal.Amendments.Where(a => !journal.Predictions.Any(p => p.Ticker == a.Ticker && a.Date <= p.MadeAt)))
        {
            warnings.Add(new ImportWarning(amendment.File, $"amendments[{amendment.Index}]", "Not imported: no prediction on this ticker was made on or after the amendment's date, so no thesis can cite it without hindsight."));
        }

        // Strategies published by an earlier run are listed too, so every run accounts for every write it owns.
        List<PlannedWrite> strategies =
        [
            .. published.Where(p => p.Key.StartsWith(StrategyKey(string.Empty), StringComparison.Ordinal)).Select(p => Done(p.Key, WriteKind.Strategy, string.Empty, p.Value)),
        ];

        // A default strategy is published only for a thesis that will be sent.
        foreach (PlannedWrite thesis in theses.Where(t => t.Status == PlanStatus.Ready))
        {
            families.UnionWith(thesis.DependsOn.Where(d => d.StartsWith(StrategyKey(string.Empty), StringComparison.Ordinal)).Select(d => d[StrategyKey(string.Empty).Length..]));
        }

        strategies.AddRange(families.Select(DefaultStrategy));
        strategies.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        List<PlannedWrite> retros = Retros(journal, theses, options, published);
        List<PlannedWrite> learnings = Learnings(journal, options, retros, published);
        List<PlannedWrite> unreadable = [.. journal.Unreadable.Select(u => Invalid($"file:{u.File}", WriteKind.File, u.File, new ImportWarning(u.File, u.Path, u.Reason)))];
        return new ImportPlan([.. strategies, .. retros, .. theses, .. learnings, .. unreadable], [.. warnings]);
    }

    private static (VersionDto Strategy, string? DependsOn) Strategy(string family, ImportOptions options, IReadOnlyDictionary<string, PublishedItem> published)
    {
        if (options.Strategies.TryGetValue(family, out StrategyVersion? existing))
        {
            return (new VersionDto(existing.Id, existing.Version), null);
        }

        string key = StrategyKey(family);
        return published.TryGetValue(key, out PublishedItem? done)
            ? (new VersionDto(done.Node, done.Version ?? 1), null)
            : (new VersionDto(References.Node(key), 1), key);
    }

    /// <summary>
    /// The strategy imported theses declare when no existing one is configured: one for the StockVal method and one
    /// for speculative theses, so each keeps its own scorecard.
    /// </summary>
    private static PlannedWrite DefaultStrategy(string family)
    {
        StrategyRequest request = family == ThesisMapper.SpeculativeFamily
            ? new StrategyRequest(
                "financial-skills speculative thesis",
                "speculative_thesis",
                "Out-of-method companies: dated signposts and kill criteria with scenario ranges anchored to cited base rates, never a target price.",
                """{"source":"financial-skills","method":"investment-thesis","expiry":"earlier of next filing or 90 days"}""")
            : new StrategyRequest(
                "financial-skills StockVal value",
                "fundamental_value",
                "Quality-value screening and evaluation with the StockVal method: normalised ROE above the required return, price below base value.",
                """{"source":"financial-skills","method":"stockval","kinds":["evaluate","screen","audit"]}""");
        string key = StrategyKey(family);
        return Checked(new PlannedWrite(key, WriteKind.Strategy, string.Empty, StrategiesPath, Body(request), [], [], PlanStatus.Ready, null, [], []));
    }

    private static List<PlannedWrite> Retros(ValueJournal journal, List<PlannedWrite> theses, ImportOptions options, IReadOnlyDictionary<string, PublishedItem> published)
    {
        List<PlannedWrite> items = [];
        foreach (JournalRetro retro in journal.Retros)
        {
            if (retro.PredictionIds.IsEmpty)
            {
                items.Add(Invalid($"retro:{retro.Stem}", WriteKind.Retrospective, retro.File, new ImportWarning(retro.File, "Predictions reviewed", "List the reviewed prediction ids on the \"Predictions reviewed:\" line; a Quorix retrospective reviews one thesis.")));
                continue;
            }

            foreach (string predictionId in retro.PredictionIds)
            {
                string key = RetroKey(retro.Stem, predictionId);
                string thesisKey = ThesisKey(predictionId);
                if (published.TryGetValue(key, out PublishedItem? done))
                {
                    items.Add(Done(key, WriteKind.Retrospective, retro.File, done));
                }
                else if (published.TryGetValue(thesisKey, out PublishedItem? thesis))
                {
                    if (retro.Date < DateOnly.FromDateTime(thesis.AcceptedAt.UtcDateTime))
                    {
                        items.Add(Invalid(key, WriteKind.Retrospective, retro.File, new ImportWarning(retro.File, string.Empty, $"Written before {predictionId} was published to Quorix, so it reviews the journal's own period, which Quorix did not score.")));
                        continue;
                    }

                    RetroMapper.Result result = RetroMapper.Map(retro, predictionId, thesis, options.LinksAsLeads);
                    items.Add(result.Request is null
                        ? new PlannedWrite(key, WriteKind.Retrospective, retro.File, RetrospectivesPath, null, [], [], PlanStatus.Invalid, Summary(result.Errors), result.Warnings, result.Errors)
                        : Checked(new PlannedWrite(key, WriteKind.Retrospective, retro.File, RetrospectivesPath, Body(result.Request), [], [], PlanStatus.Ready, null, result.Warnings, [])));
                }
                else if (theses.Any(t => t.Key == thesisKey && t.Status == PlanStatus.Ready))
                {
                    items.Add(Deferred(key, WriteKind.Retrospective, retro.File, $"{predictionId} is published in this run; Quorix accepts its retrospective once it expires, a kill criterion is met or you exit, so run the import again then."));
                }
                else
                {
                    items.Add(Invalid(key, WriteKind.Retrospective, retro.File, new ImportWarning(retro.File, "Predictions reviewed", $"{predictionId} is not a thesis on Quorix (it is not in the journal, or it could not be imported), so there is nothing to review.")));
                }
            }
        }

        return items;
    }

    private static List<PlannedWrite> Learnings(ValueJournal journal, ImportOptions options, List<PlannedWrite> retros, IReadOnlyDictionary<string, PublishedItem> published)
    {
        const string File = "learnings.md";
        List<PlannedWrite> items = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (JournalLearning learning in journal.Learnings)
        {
            string key = LearningKey(learning.Id);
            string path = $"line {learning.Line}";
            if (!seen.Add(learning.Id))
            {
                items.Add(Invalid($"{key}@line{learning.Line}", WriteKind.Learning, File, new ImportWarning(File, path, $"Another row of learnings.md has the id {learning.Id}; give each learning its own id. Only the first row is planned.")));
                continue;
            }

            if (published.TryGetValue(key, out PublishedItem? done))
            {
                items.Add(Done(key, WriteKind.Learning, File, done));
                continue;
            }

            if (learning.Status == "retired")
            {
                items.Add(Invalid(key, WriteKind.Learning, File, new ImportWarning(File, path, "Not imported: retired locally, so it is not offered to the network as a hypothesis.")));
                continue;
            }

            List<ImportWarning> warnings = [];
            if (learning.Status == "adopted")
            {
                warnings.Add(new ImportWarning(File, path, "Enters Quorix as a hypothesis: local adoption is not carried over, because adoption on Quorix counts supporting retrospectives from independent owners."));
            }
            else if (learning.Status != "hypothesis")
            {
                warnings.Add(new ImportWarning(File, path, "Converted: the status is not hypothesis, adopted or retired; it enters Quorix as a hypothesis."));
            }

            List<ImportWarning> errors = [];
            if (!options.Learnings.TryGetValue(learning.Id, out LearningMapping? mapping))
            {
                errors.Add(new ImportWarning(File, path, $"A Quorix learning is a parameter change, not prose: add learnings.{learning.Id} to the config file with parameter, delta, direction and context."));
            }

            if (learning.Statement.Length == 0 || ContentLimits.CharacterCount(learning.Statement) > ContentLimits.LearningConditionMaxLength)
            {
                errors.Add(new ImportWarning(File, path, $"The statement becomes the learning's condition, which must be 1-{ContentLimits.LearningConditionMaxLength} characters."));
            }

            if (errors.Count > 0)
            {
                items.Add(new PlannedWrite(key, WriteKind.Learning, File, LearningsPath, null, [], [], PlanStatus.Invalid, Summary(errors), [.. warnings], [.. errors]));
                continue;
            }

            List<string> derived = [];
            List<string> dependsOn = [];
            List<string> missing = [];
            foreach (string retroStem in learning.RetroIds)
            {
                int before = derived.Count;
                foreach (PublishedItem retro in published.Where(p => p.Key.StartsWith($"retro:{retroStem}:", StringComparison.Ordinal)).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value))
                {
                    derived.Add(retro.Node);
                }

                foreach (PlannedWrite retro in retros.Where(r => r.Status == PlanStatus.Ready && r.Key.StartsWith($"retro:{retroStem}:", StringComparison.Ordinal)))
                {
                    derived.Add(References.Node(retro.Key));
                    dependsOn.Add(retro.Key);
                }

                if (derived.Count == before)
                {
                    missing.Add(retroStem);
                }
            }

            if (derived.Count == 0)
            {
                items.Add(Deferred(key, WriteKind.Learning, File, "None of its evidence retrospectives is on Quorix yet; a learning is derived from at least one of your own. Run the import again once one is published."));
                continue;
            }

            // A published learning's derivation is fixed, so a citation left out now is left out for good.
            foreach (string stem in missing)
            {
                warnings.Add(new ImportWarning(File, path, $"Not imported: the citation of retrospective {stem}, which is not on Quorix and not ready in this run; the learning is published derived from the others and will not cite it later. Publish that retrospective first if it must be cited."));
            }

            if (derived.Count > ContentLimits.MaxListItems)
            {
                warnings.Add(new ImportWarning(File, path, $"Not imported: retrospectives past the {ContentLimits.MaxListItems} a learning can cite."));
                derived = derived[..ContentLimits.MaxListItems];
                dependsOn = [.. dependsOn.Where(d => derived.Contains(References.Node(d)))];
            }

            LearningRequest request = new(mapping!.Context, learning.Statement, new AdjustmentDto(mapping.Parameter, mapping.Delta), mapping.Direction, derived);
            items.Add(Checked(new PlannedWrite(key, WriteKind.Learning, File, LearningsPath, Body(request), [.. dependsOn], [], PlanStatus.Ready, null, [.. warnings], [])));
        }

        return items;
    }

    /// <summary>The ready item, or the item refused with the fields Quorix's text rules would reject.</summary>
    private static PlannedWrite Checked(PlannedWrite item)
    {
        WriteSafety.Report report = WriteSafety.Check(item.Source.Length == 0 ? item.Key : item.Source, item.Body!);
        return report.Problems.Count == 0
            ? item with { Warnings = [.. item.Warnings, .. report.Warnings] }
            : item with { Body = null, DependsOn = [], Status = PlanStatus.Invalid, Reason = Summary(report.Problems), Errors = [.. report.Problems], Warnings = [.. item.Warnings, .. report.Warnings] };
    }

    private static JsonObject Body<T>(T request) => JsonSerializer.SerializeToNode(request, WireJson.Options)!.AsObject();

    private static PlannedWrite Done(string key, WriteKind kind, string source, PublishedItem item) =>
        new(key, kind, source, string.Empty, null, [], [], PlanStatus.Published, $"Published as {item.Node} on {Invariant.Day(DateOnly.FromDateTime(item.AcceptedAt.UtcDateTime))}.", [], []);

    private static PlannedWrite Deferred(string key, WriteKind kind, string source, string reason) =>
        new(key, kind, source, string.Empty, null, [], [], PlanStatus.Deferred, reason, [], []);

    private static PlannedWrite Invalid(string key, WriteKind kind, string source, ImportWarning error) =>
        new(key, kind, source, string.Empty, null, [], [], PlanStatus.Invalid, error.Message, [], [error]);

    private static string Summary(IReadOnlyList<ImportWarning> errors) => errors.Count == 1 ? errors[0].Message : $"{errors[0].Message} ({errors.Count - 1} more)";
}
