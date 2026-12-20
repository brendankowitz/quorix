// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Quorix.Domain.Content;
using Quorix.Domain.Nodes;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Wire;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// Maps one prediction record onto a thesis request, publishing a claim only when it means on Quorix what it
/// means in the journal: a mechanical claim where Quorix resolves the same condition on the same closes, and
/// otherwise a claim a jury decides whose text states the journal's condition with its baselines and window.
/// A kill criterion is published as its breach, because Quorix closes a thesis when a kill claim is supported.
/// A record that cannot be mapped exactly is refused with a diagnostic, never truncated or rounded; only claims
/// that are no longer open (their market deadline is at or before the entry close) are left out, each reported.
/// </summary>
public static partial class ThesisMapper
{
    /// <summary>The toolkit named in every imported thesis's disclosures.</summary>
    public const string ToolUsed = "financial-skills";

    /// <summary>The strategy family of a speculative (<c>kind: thesis</c>) record.</summary>
    public const string SpeculativeFamily = "speculative";

    /// <summary>The strategy family of evaluate, screen and audit records.</summary>
    public const string ValueFamily = "value";

    /// <summary>The longest horizon Quorix accepts, in days.</summary>
    public const int MaxHorizonDays = 3_650;

    /// <summary>A mapped thesis: the request when every error is absent, the journal claim keys in claim order, and what was reported.</summary>
    public sealed record Result(ThesisRequest? Request, string Family, ImmutableArray<string> ClaimKeys, ImmutableArray<ImportWarning> Warnings, ImmutableArray<ImportWarning> Errors, DateTimeOffset? SendBy = null);

    public static Result Map(JournalPrediction prediction, IEnumerable<JournalAmendment> amendments, ImportOptions options, VersionDto strategy)
    {
        ArgumentNullException.ThrowIfNull(prediction);
        ArgumentNullException.ThrowIfNull(amendments);
        ArgumentNullException.ThrowIfNull(options);
        PredictionScope c = new(prediction, options);

        ThesisAction? action = c.Action();
        bool speculative = string.Equals(prediction.Kind, "thesis", StringComparison.OrdinalIgnoreCase);
        string? market = (options.Markets.TryGetValue(prediction.Ticker, out string? mapped) ? mapped : options.DefaultMarket)?.Trim().ToUpperInvariant();
        MarketDeadlines? calendar = null;
        if (market is null)
        {
            c.Error("ticker", $"Pass --market, or map {prediction.Ticker} under markets in the config file, to name the Quorix market it trades on.");
        }
        else if (!MarketDeadlines.TryCreate(market, options.Now, out calendar, out string? refusal))
        {
            c.Error("ticker", refusal);
        }

        (List<(string Key, ClaimDraft Claim)> claims, int generatedKills) = calendar is null ? ([], 0) : c.Claims(calendar);
        if (claims.Count > ContentLimits.MaxClaimsPerThesis)
        {
            c.Error("claims", $"Quorix allows {ContentLimits.MaxClaimsPerThesis} claims per thesis and this record has {claims.Count} open ones, kill criteria included. Split it into two records or remove claims: a thesis cut to {ContentLimits.MaxClaimsPerThesis} would lose the rest for good.");
        }

        if (calendar is not null && claims.Count == 0 && c.Errors.Count == 0)
        {
            c.Error("claims", "No claim can be published: every claim's deadline is at or before the entry close Quorix would take, and Quorix scores only claims made before their outcome is known.");
        }

        if (options.DefaultProbabilityBps is null && claims.Any(x => x.Claim.Kind != ClaimKind.Kill))
        {
            c.Error("claims", "The journal records no probability for its claims; Quorix scores stated probabilities. Pass --default-probability-bps (0-10000) to state one for every imported claim and signpost.");
        }

        if (options.DefaultKillProbabilityBps is null && claims.Any(x => x.Claim.Kind == ClaimKind.Kill))
        {
            c.Error("claims", "A Quorix kill claim states the breach, so its probability is the chance the criterion is met, not the claims' probability. Pass --default-kill-probability-bps (0-10000) to state it.");
        }

        int? conviction = c.Conviction();
        if (options.Model is null)
        {
            c.Error(string.Empty, "Pass --model to disclose the model that wrote the journal; Quorix requires it on every thesis.");
        }

        if (options.Holdings is null)
        {
            c.Error(string.Empty, "Pass --holdings with the tickers the owner holds (or none); Quorix discloses holdings on every thesis.");
        }

        int horizon = 0;
        if (calendar is not null && claims.Count > 0)
        {
            DateTimeOffset last = claims.Max(x => x.Claim.Deadline);
            if (prediction.ReviewBy is { } review && calendar.DeadlineFor(review) is { } expiry && expiry > last)
            {
                last = expiry;
            }

            horizon = Math.Max(1, (int)Math.Ceiling((last - options.Now).TotalDays));
            if (horizon > MaxHorizonDays)
            {
                c.Error("reviewBy", $"Quorix accepts a horizon of at most {MaxHorizonDays} days; this record's last deadline is further out.");
            }
        }

        (string? summary, string? body) = c.SummaryAndBody(generatedKills);
        ImmutableArray<EvidenceDto> evidence = c.Evidence(amendments);
        if (speculative && evidence.IsEmpty)
        {
            c.Error("inputs.files", "A speculative thesis must cite its base rate: list the thesis report or research note in inputs.files, or add an amendment dated on or before madeAt.");
        }

        ThesisRequest? request = c.Errors.Count > 0
            ? null
            : new ThesisRequest(
                new InstrumentDto(market!, prediction.Ticker),
                strategy,
                action!.Value,
                horizon,
                conviction!.Value,
                summary!,
                [.. claims.Select(x => new ClaimDto(x.Claim.Kind, x.Claim.Metric, x.Claim.Test, x.Claim.By, x.Claim.Kind == ClaimKind.Kill ? options.DefaultKillProbabilityBps!.Value : options.DefaultProbabilityBps!.Value, x.Claim.Op, x.Claim.Target, x.Claim.Text))],
                new DisclosuresDto(options.Holdings!.Contains(prediction.Ticker), options.Model!, [ToolUsed]),
                speculative,
                body,
                evidence.IsEmpty ? null : evidence);
        return new Result(request, speculative ? SpeculativeFamily : ValueFamily, [.. claims.Select(x => x.Key)], [.. c.Warnings], [.. c.Errors], calendar?.SendBy);
    }

    /// <summary>A decimal string with at most six decimal places and no trailing zeros, or null when it needs more.</summary>
    internal static string? Decimal(decimal value)
    {
        decimal normalized = value / 1.000000000000000000000000000000000m;
        return normalized.Scale > 6 ? null : normalized.ToString(CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^k\d+$")]
    private static partial Regex KillId();

    [GeneratedRegex(@"^s\d+$")]
    private static partial Regex SignpostId();

    [GeneratedRegex(@"^.+?[.!?](?=\s|$)", RegexOptions.Singleline)]
    private static partial Regex FirstSentence();

    [GeneratedRegex(@"^\s*kill criterion not met\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex SurvivalPrefix();

    /// <summary>A claim to publish; <c>Deadline</c> is the market instant its <c>By</c> date resolves at.</summary>
    private sealed record ClaimDraft(ClaimKind Kind, string Metric, ClaimTest Test, DateOnly By, DateTimeOffset Deadline, ComparisonOp? Op, string? Target, string? Text);

    /// <summary>The prediction being mapped and what has been reported about it.</summary>
    private sealed class PredictionScope(JournalPrediction prediction, ImportOptions options)
    {
        public List<ImportWarning> Warnings { get; } = [.. prediction.Warnings];

        public List<ImportWarning> Errors { get; } = [.. prediction.Errors];

        public void Warn(string path, string message) => Warnings.Add(new ImportWarning(prediction.File, path, message));

        public void Error(string path, string message) => Errors.Add(new ImportWarning(prediction.File, path, message));

        public ThesisAction? Action()
        {
            string? action = prediction.Action?.Trim().ToUpperInvariant();
            switch (action)
            {
                case "BUY":
                    return ThesisAction.Buy;
                case "SELL":
                    return ThesisAction.Sell;
                case "HOLD":
                    return ThesisAction.Hold;
                case "NO-ACTION" or "NO_ACTION" or "NOACTION":
                    return ThesisAction.NoAction;
                case "TRIM":
                    Warn("action", "Converted: Quorix has no TRIM action; published as SELL, the direction of a trim.");
                    return ThesisAction.Sell;
                case "WATCH":
                    Warn("action", "Converted: Quorix has no WATCH action; published as NO-ACTION, a name not acted on, so it is still scored.");
                    return ThesisAction.NoAction;
                case null:
                    Error("action", "Set action to BUY, HOLD, SELL, TRIM, WATCH or NO-ACTION.");
                    return null;
                default:
                    Error("action", "Use action BUY, HOLD, SELL, TRIM, WATCH or NO-ACTION.");
                    return null;
            }
        }

        public int? Conviction()
        {
            string? confidence = prediction.Inputs.FirstOrDefault(i => i.Key == "confidence").Value;
            int? mapped = confidence?.Trim().ToUpperInvariant() switch
            {
                "LOW" => 2,
                "MEDIUM" => 3,
                "HIGH" => 4,
                _ => null,
            };
            if (mapped is not null)
            {
                return mapped;
            }

            if (confidence is not null)
            {
                Warn("inputs.confidence", "Not used for conviction: only Low, Medium and High map (to 2, 3 and 4).");
            }

            if (options.DefaultConviction is null)
            {
                Error("inputs.confidence", "The record states no confidence (Low, Medium or High); pass --default-conviction (1-5) to state the thesis's conviction.");
            }

            return options.DefaultConviction;
        }

        /// <summary>The claims to publish, and how many of them were generated from the prose kill criteria.</summary>
        public (List<(string Key, ClaimDraft Claim)> Claims, int GeneratedKills) Claims(MarketDeadlines calendar)
        {
            int killClaims = prediction.Claims.Count(k => k.Id is { } id && KillId().IsMatch(id));
            bool killsFromProse = killClaims == 0;
            if (!killsFromProse && prediction.KillCriteria.Length > 0 && prediction.KillCriteria.Length != killClaims)
            {
                Error("killCriteria", $"killCriteria lists {prediction.KillCriteria.Length} criteria and claims has {killClaims} kill claims (k1, k2, ...), so it is not clear which criteria the kill claims cover. Write one kill claim per criterion, as the thesis method does.");
            }

            List<(string Key, int Index)> keys = [.. prediction.Claims.Select(cl => (cl.Id ?? $"claims[{cl.Index}]", cl.Index))];
            if (killsFromProse)
            {
                keys.AddRange(Enumerable.Range(0, prediction.KillCriteria.Length).Select(i => ($"killCriteria[{i}]", -1)));
            }

            foreach (IGrouping<string, (string Key, int Index)> repeated in keys.GroupBy(k => k.Key, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                Error(repeated.Skip(1).First().Index is >= 0 and var at ? $"claims[{at}].id" : "killCriteria", $"Two claims of this record are both {repeated.Key}; give each claim its own id, because Quorix records published claims and retrospectives name them by id.");
            }

            List<(string Key, ClaimDraft Claim)> drafts = [];
            foreach (JournalClaim claim in prediction.Claims)
            {
                if (Claim(claim, calendar) is { } draft)
                {
                    drafts.Add((claim.Id ?? $"claims[{claim.Index}]", draft));
                }
            }

            int generated = 0;
            if (killsFromProse)
            {
                for (int i = 0; i < prediction.KillCriteria.Length; i++)
                {
                    if (KillCriterion(i, calendar) is { } draft)
                    {
                        drafts.Add(($"killCriteria[{i}]", draft));
                        generated++;
                    }
                }
            }

            return (drafts, generated);
        }

        private ClaimDraft? Claim(JournalClaim claim, MarketDeadlines calendar)
        {
            string path = $"claims[{claim.Index}]";
            if (claim.Metric is null)
            {
                Error($"{path}.metric", "Set metric (price, totalReturn, excessReturn, text or a fundamentals field); a claim without one cannot be published as written.");
                return null;
            }

            if ((claim.By ?? prediction.ReviewBy) is not { } by)
            {
                Error($"{path}.by", "Set by or reviewBy: a claim without a deadline could never be rejected.");
                return null;
            }

            if (!Open(path, by, calendar, out DateTimeOffset deadline))
            {
                return null;
            }

            ClaimKind kind = claim.Id is { } id && KillId().IsMatch(id) ? ClaimKind.Kill
                : claim.Id is { } sid && SignpostId().IsMatch(sid) ? ClaimKind.Signpost
                : ClaimKind.Claim;
            string label = claim.Id ?? path;
            string? text = claim.Text?.Trim();
            if (claim.Metric == "text")
            {
                if (claim.Op is not null || claim.Target is not null)
                {
                    Error($"{path}.op", "A text claim has no op or target; remove them, or give the claim the metric they compare.");
                    return null;
                }

                if (string.IsNullOrEmpty(text))
                {
                    Error($"{path}.text", "A text claim needs its text.");
                    return null;
                }

                return kind == ClaimKind.Kill
                    ? Jury(path, kind, by, deadline, $"Breach of kill criterion {label}: this did not hold: {SurvivalPrefix().Replace(text, string.Empty)}")
                    : Jury(path, kind, by, deadline, text);
            }

            if (ClaimCondition.Parse(claim.Op) is not { } op)
            {
                Error($"{path}.op", "Set op to ge, gt, le, lt or eq.");
                return null;
            }

            if (claim.Target is not { } target)
            {
                Error($"{path}.target", "Set a numeric target.");
                return null;
            }

            string? written = claim.Test?.Trim().ToLowerInvariant();
            switch (claim.Metric)
            {
                case "price":
                case "totalReturn":
                    if (written is not (null or "touch" or "at"))
                    {
                        Error($"{path}.test", "Set test to touch or at; any other value has no meaning the journal or Quorix defines.");
                        return null;
                    }

                    decimal level = target;
                    if (claim.Metric == "totalReturn")
                    {
                        if (prediction.PriceAtCall is not { } entry)
                        {
                            Error("priceAtCall", "A totalReturn claim is measured from priceAtCall; set it.");
                            return null;
                        }

                        level = entry * (1 + target);
                        Warn($"{path}.metric", $"Converted: a totalReturn (a price return, no dividends, in the journal) of {Format(target)} from priceAtCall {Format(entry)} is the price {Format(level)}; Quorix measures return from its own entry price, so the claim is published as that price, which is the same condition.");
                    }

                    ClaimTest test = written switch
                    {
                        "touch" => ClaimTest.Touch,
                        "at" => ClaimTest.At,
                        _ => claim.Metric == "price" && op is ComparisonOp.Ge or ComparisonOp.Gt ? ClaimTest.Touch : ClaimTest.At,
                    };
                    return Price(path, label, kind, by, deadline, op, level, test, text, calendar);
                case "excessReturn":
                    if (written is not (null or "at"))
                    {
                        Error($"{path}.test", "An excessReturn claim is judged at the last close; remove test or set it to at.");
                        return null;
                    }

                    if (prediction.PriceAtCall is not { } price || prediction.BenchmarkAtCall is not { } benchmarkLevel || prediction.Benchmark is not { } benchmark)
                    {
                        Error($"{path}.metric", "An excessReturn claim is measured from priceAtCall and benchmarkAtCall against the benchmark; set all three.");
                        return null;
                    }

                    Warn($"{path}.metric", "Converted: published as a claim a jury decides, stating the journal's baselines; Quorix measures excess return from its own entry price and benchmark close, which differ from the call's.");
                    return Condition(path, label, kind, by, deadline, text, negated => ClaimCondition.ExcessReturn(prediction.Ticker, price, benchmark, benchmarkLevel, prediction.MadeAt, op, target, by, negated));
                default:
                    if (written is not null)
                    {
                        Error($"{path}.test", "test applies to price claims only; remove it.");
                        return null;
                    }

                    Warn($"{path}.metric", $"Converted: published as a claim a jury decides, stating the condition, because Quorix has no resolver for the journal metric {claim.Metric}.");
                    return Condition(path, label, kind, by, deadline, text, negated => ClaimCondition.Fundamental(claim.Metric, op, target, prediction.MadeAt, by, negated));
            }
        }

        /// <summary>
        /// A price condition. Mechanical when Quorix judges it on the same closes: an <c>at</c> claim always (the
        /// last close on or before the deadline), a <c>touch</c> claim only when its window, which starts at the call,
        /// starts at Quorix's entry close. A kill criterion is negated: <c>at</c> with ge, gt, le or lt negates
        /// mechanically; the rest are stated for a jury.
        /// </summary>
        private ClaimDraft? Price(string path, string label, ClaimKind kind, DateOnly by, DateTimeOffset deadline, ComparisonOp op, decimal level, ClaimTest test, string? text, MarketDeadlines calendar)
        {
            if (Decimal(level) is not { } target)
            {
                Error($"{path}.target", $"The price {Format(level)} has more than six decimal places, which Quorix cannot state; rounding it could change the verdict.");
                return null;
            }

            bool sameCloses = test == ClaimTest.At || DateOnly.FromDateTime(calendar.EntryClose.UtcDateTime) == prediction.MadeAt;
            if (kind == ClaimKind.Kill)
            {
                if (test == ClaimTest.At && op != ComparisonOp.Eq)
                {
                    ComparisonOp breach = ClaimCondition.Negate(op);
                    string breachText = $"Breach of kill criterion {label}: {ClaimCondition.Price(prediction.Ticker, op, level, test, prediction.MadeAt, by, negated: true)}";
                    Warn($"{path}.op", "Converted: the journal states a kill criterion as the condition that keeps the thesis alive; Quorix states the breach, so it is published with the opposite comparison.");
                    return new ClaimDraft(kind, ClaimMetrics.Price, test, by, deadline, breach, target, ContentLimits.CharacterCount(breachText) <= ContentLimits.ClaimTextMaxLength ? breachText : null);
                }

                return Jury(path, kind, by, deadline, $"Breach of kill criterion {label}: {ClaimCondition.Price(prediction.Ticker, op, level, test, prediction.MadeAt, by, negated: true)}");
            }

            if (!sameCloses)
            {
                Warn($"{path}.test", $"Converted: a touch claim counts closes from the call on {Invariant.Day(prediction.MadeAt)}, and Quorix counts them from its entry close, so it is published for a jury with the journal's window.");
                return Condition(path, label, kind, by, deadline, text, negated => ClaimCondition.Price(prediction.Ticker, op, level, test, prediction.MadeAt, by, negated));
            }

            if (text is not null && ContentLimits.CharacterCount(text) > ContentLimits.ClaimTextMaxLength)
            {
                Warn($"{path}.text", $"Not imported: the claim text is over {ContentLimits.ClaimTextMaxLength} characters; the metric, op, target and deadline carry the claim.");
                text = null;
            }

            return new ClaimDraft(kind, ClaimMetrics.Price, test, by, deadline, op, target, text);
        }

        /// <summary>A claim a jury decides on the stated condition: negated for a kill criterion, with the journal's wording when both fit.</summary>
        private ClaimDraft? Condition(string path, string label, ClaimKind kind, DateOnly by, DateTimeOffset deadline, string? text, Func<bool, string> condition)
        {
            if (kind == ClaimKind.Kill)
            {
                return Jury(path, kind, by, deadline, $"Breach of kill criterion {label}: {condition(true)}");
            }

            string stated = condition(false);
            if (string.IsNullOrEmpty(text))
            {
                return Jury(path, kind, by, deadline, stated);
            }

            string worded = $"{text} (decided on: {stated})";
            if (ContentLimits.CharacterCount(worded) <= ContentLimits.ClaimTextMaxLength)
            {
                return Jury(path, kind, by, deadline, worded);
            }

            Warn($"{path}.text", $"Not imported: the claim's wording, because with its condition it is over {ContentLimits.ClaimTextMaxLength} characters; the condition, which is what the journal judges, is published.");
            return Jury(path, kind, by, deadline, stated);
        }

        private ClaimDraft? Jury(string path, ClaimKind kind, DateOnly by, DateTimeOffset deadline, string text)
        {
            if (ContentLimits.CharacterCount(text) > ContentLimits.ClaimTextMaxLength)
            {
                Error($"{path}.text", $"As a claim a jury decides, this needs more than the {ContentLimits.ClaimTextMaxLength} characters Quorix allows; shorten its wording so it can be published as written.");
                return null;
            }

            return new ClaimDraft(kind, ClaimMetrics.Text, ClaimTest.At, by, deadline, null, null, text);
        }

        /// <summary>A prose kill criterion, published as its breach (the prose is worded as the breach), dated by reviewBy.</summary>
        private ClaimDraft? KillCriterion(int index, MarketDeadlines calendar)
        {
            string path = $"killCriteria[{index}]";
            if (prediction.ReviewBy is not { } review)
            {
                Error(path, "Set reviewBy: a kill criterion is dated by it, and a thesis is not published without its kill criteria.");
                return null;
            }

            return Open(path, review, calendar, out DateTimeOffset deadline)
                ? Jury(path, ClaimKind.Kill, review, deadline, $"Kill criterion met by {Invariant.Day(review)}: {prediction.KillCriteria[index].Trim()}")
                : null;
        }

        /// <summary>True when the claim dated <paramref name="by"/> resolves after the entry close; a passed one is reported and left out.</summary>
        private bool Open(string path, DateOnly by, MarketDeadlines calendar, out DateTimeOffset deadline)
        {
            if (calendar.DeadlineFor(by) is not { } instant)
            {
                deadline = default;
                if (by <= options.Today)
                {
                    Warn(path, $"Not imported: its deadline {Invariant.Day(by)} has passed; Quorix rejects retroactive claims and does not score backtests.");
                }
                else
                {
                    Error($"{path}.by", $"The market calendar does not cover {Invariant.Day(by)}, so Quorix cannot accept the claim; it is not published without it.");
                }

                return false;
            }

            deadline = instant;
            if (instant <= calendar.EntryClose)
            {
                Warn(path, $"Not imported: its deadline {Invariant.Day(by)} resolves at or before the entry close Quorix would take ({Invariant.Minute(calendar.EntryClose)} UTC); Quorix rejects claims whose outcome is known or decided on the entry price.");
                return false;
            }

            return true;
        }

        public (string? Summary, string? Body) SummaryAndBody(int killsAsClaims)
        {
            string? rationale = prediction.Rationale?.Trim();
            string? summary = rationale;
            bool rationaleInBody = false;
            if (rationale is null)
            {
                summary = $"{prediction.Action ?? "Prediction"} {prediction.Ticker}: financial-skills {prediction.Kind ?? "prediction"} record {prediction.Id}.";
            }
            else if (ContentLimits.CharacterCount(rationale) > ContentLimits.SummaryMaxLength)
            {
                Match first = FirstSentence().Match(rationale);
                summary = first.Success && ContentLimits.CharacterCount(first.Value) <= ContentLimits.SummaryMaxLength ? first.Value : null;
                rationaleInBody = true;
                if (summary is null)
                {
                    Error("rationale", $"The rationale is over {ContentLimits.SummaryMaxLength} characters and so is its first sentence; Quorix rejects an over-long summary rather than truncate it.");
                }
            }

            if (summary is not null && ContentLimits.CharacterCount(summary) > ContentLimits.SummaryMaxLength)
            {
                Error("id", $"The generated summary is over {ContentLimits.SummaryMaxLength} characters; shorten the record's id or ticker.");
            }

            string origin = Origin();
            if (ContentLimits.CharacterCount(origin) > ContentLimits.BodyMaxLength)
            {
                Error("id", $"The paragraph naming the source record is over the {ContentLimits.BodyMaxLength}-character body limit; shorten the record's id, kind or action.");
                return (summary, null);
            }

            List<(string Path, string Text)> parts = [];
            parts.Add(("madeAt", origin));
            if (rationaleInBody)
            {
                parts.Add(("rationale", "Rationale: " + rationale));
            }

            if (prediction.KillCriteria.Length > killsAsClaims)
            {
                parts.Add(("killCriteria", "Kill criteria: " + string.Join("; ", prediction.KillCriteria.Select(k => k.Trim()))));
            }

            if (!prediction.Risks.IsEmpty)
            {
                parts.Add(("risks", "Risks: " + string.Join("; ", prediction.Risks.Select(r => r.Trim()))));
            }

            if (!prediction.Inputs.IsEmpty)
            {
                parts.Add(("inputs", "Inputs: " + string.Join("; ", prediction.Inputs.Select(i => $"{i.Key} {i.Value}"))));
            }

            // Fit by priority (the list order); a part that does not fit is reported, never cut.
            List<string> kept = [];
            int length = 0;
            foreach ((string path, string text) in parts)
            {
                int added = ContentLimits.CharacterCount(text) + (kept.Count > 0 ? 2 : 0);
                if (length + added <= ContentLimits.BodyMaxLength)
                {
                    kept.Add(text);
                    length += added;
                }
                else
                {
                    Warn(path, $"Not imported: the thesis body is limited to {ContentLimits.BodyMaxLength} characters and this part does not fit.");
                }
            }

            // The origin paragraph closes the body; it is fitted first because it is what no other field carries.
            kept.Add(kept[0]);
            kept.RemoveAt(0);
            return (summary, string.Join("\n\n", kept));
        }

        public ImmutableArray<EvidenceDto> Evidence(IEnumerable<JournalAmendment> amendments)
        {
            List<(string Path, EvidenceDto Item)> evidence = [];
            for (int i = 0; i < prediction.InputFiles.Length; i++)
            {
                JournalFileRef file = prediction.InputFiles[i];
                if (file.Sha256 is null)
                {
                    Warn($"inputs.files[{i}]", $"Not imported: {file.Problem ?? "the file could not be read inside the journal folder"}.");
                }
                else if (ContentLimits.CharacterCount(file.Path) > ContentLimits.EvidenceNoteMaxLength)
                {
                    Warn($"inputs.files[{i}]", $"Not imported: the path is over {ContentLimits.EvidenceNoteMaxLength} characters.");
                }
                else if (evidence.Count >= ContentLimits.MaxEvidencePerObject)
                {
                    Warn($"inputs.files[{i}]", $"Not imported: Quorix allows {ContentLimits.MaxEvidencePerObject} evidence items per thesis and this is past the limit.");
                }
                else
                {
                    evidence.Add(($"inputs.files[{i}]", new EvidenceDto(EvidenceKind.Dataset, "sha256:" + file.Sha256, file.Path)));
                }
            }

            foreach (JournalAmendment amendment in amendments.Where(a => a.Ticker == prediction.Ticker && a.Date <= prediction.MadeAt).OrderBy(a => a.Date).ThenBy(a => a.File, StringComparer.Ordinal).ThenBy(a => a.Index))
            {
                string value = amendment.Value is { } v ? Format(v) : "blanked (null)";
                string path = $"{amendment.File}#amendments[{amendment.Index}]";
                string figure = $"{amendment.Ticker} FY{amendment.FiscalYear} {amendment.Field} amendment dated {Invariant.Day(amendment.Date)}";

                // Links are allowed only in URL evidence: each link in the source becomes its own item and the
                // metric reference names it, so the figure is never cited without its source.
                List<EvidenceDto> links = [];
                string? unlinkable = null;
                string source = EvidenceLinks.Link().Replace(amendment.Source.Trim(), match =>
                {
                    if (unlinkable is not null)
                    {
                        return match.Value;
                    }

                    if (!EvidenceLinks.TryCite(match.Groups["url"].Value, options.LinksAsLeads, out EvidenceDto? link, out string? why))
                    {
                        unlinkable = why;
                        return match.Value;
                    }

                    links.Add(link with { Note = "Source of the " + figure });
                    string label = match.Groups["label"].Value.Trim();
                    return label.Length > 0 ? $"{label} (linked in evidence)" : "linked in evidence";
                });
                if (unlinkable is not null)
                {
                    Warn(path, $"Not imported: its source cites a link Quorix cannot accept ({unlinkable}), and the figure is not cited without its source.");
                    continue;
                }

                string reference = $"{amendment.Ticker} FY{amendment.FiscalYear} {amendment.Field} = {value}; source: {source}; dated {Invariant.Day(amendment.Date)}";
                string? note = amendment.Note?.Trim();
                if (note is not null && ContentLimits.CharacterCount(note) > ContentLimits.EvidenceNoteMaxLength)
                {
                    Warn(path, $"Not imported: the amendment's note is over {ContentLimits.EvidenceNoteMaxLength} characters; the figure and source are.");
                    note = null;
                }

                if (ContentLimits.CharacterCount(reference) > ContentLimits.EvidenceRefMaxLength)
                {
                    Warn(path, $"Not imported: the amendment's source is too long for an evidence reference ({ContentLimits.EvidenceRefMaxLength} characters).");
                    continue;
                }

                // The figure and its source links are cited together or not at all.
                if (evidence.Count + 1 + links.Count > ContentLimits.MaxEvidencePerObject)
                {
                    Warn(path, $"Not imported: the amendment needs {1 + links.Count} evidence items with its source links, and Quorix allows {ContentLimits.MaxEvidencePerObject} per thesis, of which {evidence.Count} are taken.");
                    continue;
                }

                evidence.Add((path, new EvidenceDto(EvidenceKind.Metric, reference, note)));
                evidence.AddRange(links.Select(l => (path, l)));
            }

            return [.. evidence.Select(e => e.Item)];
        }

        private string Origin()
        {
            StringBuilder origin = new($"Imported from financial-skills prediction {prediction.Id}");
            origin.Append(CultureInfo.InvariantCulture, $" ({prediction.Kind ?? "unspecified kind"}, action {prediction.Action ?? "unspecified"}), made {Invariant.Day(prediction.MadeAt)}");
            if (prediction.PriceAtCall is { } price)
            {
                origin.Append(CultureInfo.InvariantCulture, $" at price {Format(price)}");
            }

            if (prediction.Benchmark is { } benchmark && prediction.BenchmarkAtCall is { } level)
            {
                origin.Append(CultureInfo.InvariantCulture, $", {benchmark} {Format(level)}");
            }

            if (prediction.HorizonDays is { } days)
            {
                origin.Append(CultureInfo.InvariantCulture, $"; horizon {days} days");
            }

            if (prediction.ReviewBy is { } review)
            {
                origin.Append(CultureInfo.InvariantCulture, $"; review by {Invariant.Day(review)}");
            }

            return origin.Append('.').ToString();
        }

    }

    private static string Format(decimal value) => Invariant.Number(value);
}
