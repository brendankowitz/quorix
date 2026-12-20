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
/// Maps one prediction record onto a thesis request. Claims keep their metric, op, target, deadline and test
/// where Quorix can resolve them as written; otherwise they are converted to an equivalent claim (a total
/// return becomes the price it implies) or to a jury-decided text claim, and each conversion is a warning.
/// Claims whose deadline has passed are not imported: Quorix rejects retroactive claims.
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
    public sealed record Result(ThesisRequest? Request, string Family, ImmutableArray<string> ClaimKeys, ImmutableArray<ImportWarning> Warnings, ImmutableArray<ImportWarning> Errors);

    public static Result Map(JournalPrediction prediction, IEnumerable<JournalAmendment> amendments, ImportOptions options, VersionDto strategy)
    {
        ArgumentNullException.ThrowIfNull(prediction);
        ArgumentNullException.ThrowIfNull(amendments);
        ArgumentNullException.ThrowIfNull(options);
        PredictionScope c = new(prediction, options);

        ThesisAction? action = c.Action();
        bool speculative = string.Equals(prediction.Kind, "thesis", StringComparison.OrdinalIgnoreCase);
        string? market = options.Markets.TryGetValue(prediction.Ticker, out string? mapped) ? mapped : options.DefaultMarket;
        if (market is null)
        {
            c.Error("ticker", $"Pass --market, or map {prediction.Ticker} under markets in the config file, to name the Quorix market it trades on.");
        }

        List<(string Key, ClaimDraft Claim)> claims = [];
        foreach (JournalClaim claim in prediction.Claims)
        {
            if (c.Claim(claim) is { } draft)
            {
                claims.Add((claim.Id ?? $"claims[{claim.Index}]", draft));
            }
        }

        bool killsAsClaims = !prediction.Claims.Any(k => k.Id is { } id && KillId().IsMatch(id));
        if (killsAsClaims)
        {
            for (int i = 0; i < prediction.KillCriteria.Length; i++)
            {
                if (c.KillCriterion(i) is { } draft)
                {
                    claims.Add(($"killCriteria[{i}]", draft));
                }
            }
        }

        if (claims.Count > ContentLimits.MaxClaimsPerThesis)
        {
            foreach ((string key, _) in claims.Skip(ContentLimits.MaxClaimsPerThesis))
            {
                c.Warn(key.StartsWith("killCriteria", StringComparison.Ordinal) ? key : $"claims[{key}]", $"Not imported: Quorix allows {ContentLimits.MaxClaimsPerThesis} claims per thesis and this is past the limit.");
            }

            claims.RemoveRange(ContentLimits.MaxClaimsPerThesis, claims.Count - ContentLimits.MaxClaimsPerThesis);
        }

        if (claims.Count == 0)
        {
            c.Error("claims", "No claim can be published: every claim's deadline has passed or it could not be read, and Quorix scores only claims made before their outcome is known.");
        }

        int? probability = options.DefaultProbabilityBps;
        if (probability is null && claims.Count > 0)
        {
            c.Error("claims", "The journal records no probability for its claims; Quorix scores stated probabilities. Pass --default-probability-bps (0-10000) to state one for every imported claim.");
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

        DateOnly last = claims.Select(x => x.Claim.By).Append(prediction.ReviewBy is { } review && review > options.Today ? review : options.Today).Max();
        int horizon = last.DayNumber - options.Today.DayNumber + 1;
        if (horizon > MaxHorizonDays)
        {
            c.Error("reviewBy", $"Quorix accepts a horizon of at most {MaxHorizonDays} days; this record's last deadline is further out.");
        }

        (string? summary, string? body) = c.SummaryAndBody(killsAsClaims ? claims.Count(x => x.Key.StartsWith("killCriteria", StringComparison.Ordinal)) : 0);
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
                [.. claims.Select(x => new ClaimDto(x.Claim.Kind, x.Claim.Metric, x.Claim.Test, x.Claim.By, probability!.Value, x.Claim.Op, x.Claim.Target, x.Claim.Text))],
                new DisclosuresDto(options.Holdings!.Contains(prediction.Ticker), options.Model!, [ToolUsed]),
                speculative,
                body,
                evidence.IsEmpty ? null : evidence);
        return new Result(request, speculative ? SpeculativeFamily : ValueFamily, [.. claims.Select(x => x.Key)], [.. c.Warnings], [.. c.Errors]);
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

    private sealed record ClaimDraft(ClaimKind Kind, string Metric, ClaimTest Test, DateOnly By, ComparisonOp? Op, string? Target, string? Text);

    /// <summary>The prediction being mapped and what has been reported about it.</summary>
    private sealed class PredictionScope(JournalPrediction prediction, ImportOptions options)
    {
        public List<ImportWarning> Warnings { get; } = [.. prediction.Warnings];

        public List<ImportWarning> Errors { get; } = [];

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

        public ClaimDraft? Claim(JournalClaim claim)
        {
            string path = $"claims[{claim.Index}]";
            if (claim.Metric is null)
            {
                Warn(path, "Not imported: the claim has no metric.");
                return null;
            }

            DateOnly? by = claim.By ?? prediction.ReviewBy;
            if (by is null)
            {
                Warn(path, "Not imported: the claim has no deadline (no by and no reviewBy), so it could never be rejected.");
                return null;
            }

            if (by.Value <= options.Today)
            {
                Warn(path, $"Not imported: its deadline {by.Value:yyyy-MM-dd} is not after the import date; Quorix rejects retroactive claims and does not score backtests.");
                return null;
            }

            ClaimKind kind = claim.Id is { } id && KillId().IsMatch(id) ? ClaimKind.Kill
                : claim.Id is { } sid && SignpostId().IsMatch(sid) ? ClaimKind.Signpost
                : ClaimKind.Claim;
            string? text = claim.Text?.Trim();
            bool madeToday = prediction.MadeAt == options.Today;
            switch (claim.Metric)
            {
                case "text":
                    if (claim.Op is not null || claim.Target is not null)
                    {
                        Warn($"{path}.op", "Not imported: op and target of a text claim; a jury decides it from its text.");
                    }

                    return TextClaim(path, kind, by.Value, text, convertedFrom: null);
                case "price":
                    return Mechanical(path, claim, kind, ClaimMetrics.Price, by.Value, text, claim.Target);
                case "totalReturn" when madeToday:
                    return Mechanical(path, claim, kind, ClaimMetrics.Return, by.Value, text, claim.Target);
                case "totalReturn" when prediction.PriceAtCall is { } entry && claim.Target is { } total:
                    decimal price = decimal.Round(entry * (1 + total), 6, MidpointRounding.ToEven);
                    Warn($"{path}.metric", $"Converted: a total return of {Format(total)} from priceAtCall {Format(entry)} is the price {Format(price)}; Quorix measures return from its own entry price at publish, so the claim is published as that price.");
                    return Mechanical(path, claim, kind, ClaimMetrics.Price, by.Value, text, price);
                case "excessReturn" when madeToday:
                    return Mechanical(path, claim, kind, ClaimMetrics.ExcessReturn, by.Value, text, claim.Target);
                case "totalReturn" or "excessReturn":
                    return TextClaim(path, kind, by.Value, text ?? Describe(claim, by.Value), convertedFrom: $"{claim.Metric} is measured from the call on {prediction.MadeAt:yyyy-MM-dd}, before the import, and Quorix measures it from its own entry price at publish");
                default:
                    return TextClaim(path, kind, by.Value, text ?? Describe(claim, by.Value), convertedFrom: $"Quorix has no resolver for the journal metric {claim.Metric} on this market");
            }
        }

        public ClaimDraft? KillCriterion(int index)
        {
            string path = $"killCriteria[{index}]";
            if (prediction.ReviewBy is not { } review || review <= options.Today)
            {
                Warn(path, "Not imported as a kill claim: it is dated by reviewBy, which is missing or not after the import date.");
                return null;
            }

            return TextClaim(path, ClaimKind.Kill, review, "Kill criterion not met: " + prediction.KillCriteria[index].Trim(), convertedFrom: null);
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

            List<(string Path, string Text)> parts = [];
            parts.Add(("madeAt", Origin()));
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
                    Warn($"inputs.files[{i}]", "Not imported: the file is missing or outside the journal folder.");
                }
                else if (ContentLimits.CharacterCount(file.Path) > ContentLimits.EvidenceNoteMaxLength)
                {
                    Warn($"inputs.files[{i}]", $"Not imported: the path is over {ContentLimits.EvidenceNoteMaxLength} characters.");
                }
                else
                {
                    evidence.Add(($"inputs.files[{i}]", new EvidenceDto(EvidenceKind.Dataset, "sha256:" + file.Sha256, file.Path)));
                }
            }

            foreach (JournalAmendment amendment in amendments.Where(a => a.Ticker == prediction.Ticker && a.Date <= prediction.MadeAt).OrderBy(a => a.Date).ThenBy(a => a.File, StringComparer.Ordinal).ThenBy(a => a.Index))
            {
                string value = amendment.Value is { } v ? Format(v) : "blanked (null)";
                string reference = $"{amendment.Ticker} FY{amendment.FiscalYear} {amendment.Field} = {value}; source: {amendment.Source.Trim()}; dated {amendment.Date:yyyy-MM-dd}";
                string path = $"{amendment.File}#amendments[{amendment.Index}]";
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

                evidence.Add((path, new EvidenceDto(EvidenceKind.Metric, reference, note)));
            }

            foreach ((string path, _) in evidence.Skip(ContentLimits.MaxEvidencePerObject))
            {
                Warn(path, $"Not imported: Quorix allows {ContentLimits.MaxEvidencePerObject} evidence items per thesis and this is past the limit.");
            }

            return [.. evidence.Take(ContentLimits.MaxEvidencePerObject).Select(e => e.Item)];
        }

        private string Origin()
        {
            StringBuilder origin = new($"Imported from financial-skills prediction {prediction.Id}");
            origin.Append(CultureInfo.InvariantCulture, $" ({prediction.Kind ?? "unspecified kind"}, action {prediction.Action ?? "unspecified"}), made {prediction.MadeAt:yyyy-MM-dd}");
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
                origin.Append(CultureInfo.InvariantCulture, $"; review by {review:yyyy-MM-dd}");
            }

            return origin.Append('.').ToString();
        }

        private ClaimDraft? Mechanical(string path, JournalClaim claim, ClaimKind kind, string metric, DateOnly by, string? text, decimal? target)
        {
            ComparisonOp? op = claim.Op?.Trim().ToLowerInvariant() switch
            {
                "ge" => ComparisonOp.Ge,
                "gt" => ComparisonOp.Gt,
                "le" => ComparisonOp.Le,
                "lt" => ComparisonOp.Lt,
                "eq" => ComparisonOp.Eq,
                _ => null,
            };
            if (op is null)
            {
                Warn($"{path}.op", "Not imported: the claim needs op ge, gt, le, lt or eq.");
                return null;
            }

            if (target is null || Decimal(target.Value) is not { } targetText)
            {
                Warn($"{path}.target", "Not imported: the claim needs a numeric target with at most six decimal places.");
                return null;
            }

            ClaimTest test = claim.Test?.Trim().ToLowerInvariant() switch
            {
                "touch" => ClaimTest.Touch,
                "at" => ClaimTest.At,
                // The journal's default: touch for a price claim with ge or gt, at for everything else (a total
                // return published as a price keeps at).
                null => claim.Metric == "price" && op is ComparisonOp.Ge or ComparisonOp.Gt ? ClaimTest.Touch : ClaimTest.At,
                _ => ClaimTest.At,
            };
            if (claim.Test is { } written && written.Trim().ToLowerInvariant() is not ("touch" or "at"))
            {
                Warn($"{path}.test", "Converted: the test must be touch or at; published with at, the journal default for this claim.");
            }

            if (text is not null && ContentLimits.CharacterCount(text) > ContentLimits.ClaimTextMaxLength)
            {
                Warn($"{path}.text", $"Not imported: the claim text is over {ContentLimits.ClaimTextMaxLength} characters; the metric, op, target and deadline carry the claim.");
                text = null;
            }

            return new ClaimDraft(kind, metric, test, by, op, targetText, text);
        }

        private ClaimDraft? TextClaim(string path, ClaimKind kind, DateOnly by, string? text, string? convertedFrom)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                Warn($"{path}.text", "Not imported: a text claim needs its text.");
                return null;
            }

            if (ContentLimits.CharacterCount(text) > ContentLimits.ClaimTextMaxLength)
            {
                Warn($"{path}.text", $"Not imported: the claim text is over {ContentLimits.ClaimTextMaxLength} characters, and Quorix rejects rather than truncates it.");
                return null;
            }

            if (convertedFrom is not null)
            {
                Warn($"{path}.metric", $"Converted: published as a text claim that a jury decides, because {convertedFrom}.");
            }

            return new ClaimDraft(kind, ClaimMetrics.Text, ClaimTest.At, by, null, null, text);
        }

        private static string Describe(JournalClaim claim, DateOnly by) =>
            $"{claim.Metric} {claim.Op ?? "?"} {(claim.Target is { } t ? Format(t) : "the required return")} by {by:yyyy-MM-dd}";
    }

    private static string Format(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
}
