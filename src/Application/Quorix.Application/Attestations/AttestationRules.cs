// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Attest;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.Application.Attestations;

/// <summary>
/// What a report must say to fit its claim, and whether it proved right (Amendment A1, sections 4.2 and 4.4). Pure: the
/// same report on the same claim always reads the same, so a repeated request compares equal to the stored one.
/// </summary>
public static class AttestationRules
{
    /// <summary>
    /// Parses <paramref name="input"/> into the claim metric's encoding and checks it against the claim: its times lie
    /// in the claim's test window, and the stance follows from what it observed.
    /// </summary>
    /// <param name="thesis">The thesis version that asserts the claim.</param>
    /// <param name="claim">The claim.</param>
    /// <param name="input">The report, its shape already validated (<see cref="AttestationInput.Validate"/>).</param>
    public static QxResult<AttestedReport> Read(Thesis thesis, Claim claim, AttestationInput input)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(input);
        List<ValidationError> errors = [];
        // Times in UTC, as storage gives them back: the report's hash is taken from them.
        AttestedReport report = new(input.Stance, null, null, input.ObservedAt.ToUniversalTime(), input.Unit, null, input.SourceKind, input.SourceRef, input.RetrievedAt.ToUniversalTime());
        report = ClaimCondition.Of(claim) is not { } condition
            ? ReadEvent(errors, thesis, claim, input, report)
            : ReadMetric(errors, thesis, claim, condition, input, report);
        return errors.Count == 0 ? QxResult.Success(report) : QxResult.Failure<AttestedReport>(QxError.Invalid(errors));
    }

    /// <summary>
    /// The refusal of a report (as <see cref="Read"/> gave it) in another currency than the claim is counted in now, or null.
    /// Which one that is follows from the platform's configuration, which can change after a report was stored: so this is
    /// asked only of a report that would be stored, never of a repeat of one that is.
    /// </summary>
    /// <param name="claim">The claim.</param>
    /// <param name="report">The report.</param>
    /// <param name="quoteCurrency">The instrument's quote currency, or empty when unknown.</param>
    /// <param name="officialCurrency">The currency of the source that will judge the claim's amount, or null when the platform knows none.</param>
    public static QxError? CurrencyRefusal(Claim claim, AttestedReport report, string quoteCurrency, string? officialCurrency)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(quoteCurrency);
        return CountedIn(claim, quoteCurrency, officialCurrency) is not { } currency || report.Unit == currency ? null
            : QxError.Invalid([new ValidationError("unit", claim.Metric == ClaimMetrics.Price
                ? $"Send the price in {currency}, the instrument's quote currency."
                : $"Send the value in {currency}, the currency of the claim's official source, and the whole value, not thousands or millions.")]);
    }

    /// <summary>
    /// Whether a first report agreed with the official verdict; null when the verdict decides nothing. A numeric report
    /// also needs its value within the metric's tolerance of the official one where both are of the same moment: always
    /// for a claim tested at its deadline, and for a touch claim when it was observed when the official value was. Values
    /// of two different moments may both be right, so then the stance decides, but the range of a touch report says what
    /// every value between its two times was: an official one from that time must lie in it, with the same tolerance. An amount or a price in another currency
    /// than the claim is counted in says nothing about its value, so a stance that agrees is then neither right nor wrong:
    /// such a report was taken while no source for the claim was known, or the instrument was quoted in another currency.
    /// The same goes for an official return beyond what can be stored, which is kept as the largest or smallest value there is.
    /// Fails, whatever the stance, when a numeric report has lost its value, its range or the unit its metric needs, or the verdict its value or time,
    /// and when an event report has lost its answer or the answer contradicts its stance.
    /// </summary>
    /// <param name="report">The report.</param>
    /// <param name="claim">The claim.</param>
    /// <param name="official">The official verdict.</param>
    /// <param name="quoteCurrency">The currency of a price's official value, or empty when unknown.</param>
    /// <param name="options">The tolerances.</param>
    public static bool? IsRight(AttestedReport report, Claim claim, ClaimResolution official, string quoteCurrency, AttestationOptions options)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(official);
        ArgumentNullException.ThrowIfNull(quoteCurrency);
        ArgumentNullException.ThrowIfNull(options);
        if (official.Verdict is not (Verdict.Supported or Verdict.Rejected))
        {
            return null;
        }

        bool agrees = (report.Stance == AttestationStance.Confirm) == (official.Verdict == Verdict.Supported);
        if (claim.Metric == ClaimMetrics.Text)
        {
            // The answer and the stance say the same, or the row is damaged and nobody knows which of them was sent.
            bool occurred = report.Occurred ?? throw Lost("answer");
            return occurred == (report.Stance == AttestationStance.Confirm)
                ? agrees
                : throw new InvalidDataException("The stored report's answer contradicts its stance.");
        }

        // What either has lost comes before any answer, also one that does not need it: a damaged row is never scored.
        MetricValue value = report.Value ?? throw Lost("value");
        if (report.Unit is null && (claim.Metric == ClaimMetrics.Price || IsFundamentals(claim)))
        {
            throw Lost("unit");
        }

        AttestedRange? range = claim.Test == ClaimTest.Touch ? report.Range ?? throw Lost("range") : null;

        if (official is not { Observed: { } observed, Verification.ObservedAt: { } observedAt })
        {
            // A numeric verdict always rests on an observation, so this one has lost it.
            throw new InvalidDataException("The stored official result has lost its value or when it was observed.");
        }

        if (!agrees)
        {
            return false;
        }

        // The resolver shows a return past either end of what is stored as that end, so a value there is not the official one.
        if (claim.Metric is ClaimMetrics.Return or ClaimMetrics.ExcessReturn && observed.Micros is long.MaxValue or long.MinValue)
        {
            return null;
        }

        if (CountedIn(claim, quoteCurrency, DataSource.Find(official.Verification.Attribution)?.Currency) is { } currency && report.Unit != currency)
        {
            return null;
        }

        decimal actual = observed.ToDecimal();
        decimal tolerance = Tolerance(claim, actual, options);
        if (range is not null && observedAt >= range.From && observedAt <= range.To
            && (actual < range.Low.ToDecimal() - tolerance || actual > range.High.ToDecimal() + tolerance))
        {
            return false;
        }

        return (range is not null && report.ObservedAt != observedAt) || Math.Abs(value.ToDecimal() - actual) <= tolerance;

        // Every such report was stored with it. Without it, the report earns nothing and its score stays owed.
        static InvalidDataException Lost(string part) => new($"The stored report has lost its {part}.");
    }

    /// <summary>How far from <paramref name="reference"/> a value of the claim's metric may be and still agree with it.</summary>
    public static decimal Tolerance(Claim claim, decimal reference, AttestationOptions options)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(options);
        decimal size = Math.Abs(reference);
        return IsFundamentals(claim)
            ? Math.Max(size * options.FundamentalsTolerance, FundamentalsMetrics.IsPerShare(claim.Metric) ? options.FundamentalsMinPerShare : options.FundamentalsMinUnits)
            : (size * options.PriceTolerance) + (claim.Metric is ClaimMetrics.Return or ClaimMetrics.ExcessReturn ? ReturnStep : 0m);
    }

    // One step of a return as it is stored. The official one is cut off there and a report may have been rounded, so near zero
    // an accurate report can be this far off, which the relative tolerance alone would not allow. Other metrics are stored exactly.
    private static readonly decimal ReturnStep = new MetricValue(1).ToDecimal();

    // The currency of the claim's values: a price's is the instrument's, an amount's its official source's. Null when it is
    // not known, and for a metric that has none.
    private static string? CountedIn(Claim claim, string quoteCurrency, string? officialCurrency) =>
        claim.Metric == ClaimMetrics.Price ? (quoteCurrency.Length > 0 ? quoteCurrency : null)
        : IsFundamentals(claim) ? officialCurrency
        : null;

    /// <summary>True for a claim whose values are prices or amounts of money, so a report on it always names their currency.</summary>
    public static bool HasCurrency(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return claim.Metric == ClaimMetrics.Price || IsFundamentals(claim);
    }

    private static bool IsFundamentals(Claim claim) => FundamentalsMetrics.All.Contains(claim.Metric, StringComparer.Ordinal);

    private static AttestedReport ReadEvent(List<ValidationError> errors, Thesis thesis, Claim claim, AttestationInput input, AttestedReport report)
    {
        bool? occurred = input.ObservedValue switch { "true" => true, "false" => false, _ => null };
        Require(errors, occurred is not null, "observed_value", "Send true if the claim's statement came true, or false.");
        Require(errors, occurred is null || occurred == (input.Stance == AttestationStance.Confirm), "stance", "Confirm with observed_value true, or dispute with false.");
        Require(errors, input.Unit is null, "unit", "Omit unit for this claim.");
        Require(errors, input.Range is null, "range", "Omit range; only touch claims take one.");
        if (occurred == false)
        {
            // Before the deadline the event could still happen.
            Require(errors, input.ObservedAt == claim.By, "observed_at", $"Report that it did not happen as of the claim's deadline, {Exact(claim.By)}.");
        }
        else
        {
            Within(errors, thesis, claim, input.ObservedAt, "observed_at");
        }

        return report with { Occurred = occurred };
    }

    private static AttestedReport ReadMetric(List<ValidationError> errors, Thesis thesis, Claim claim, ClaimCondition condition, AttestationInput input, AttestedReport report)
    {
        bool price = claim.Metric == ClaimMetrics.Price;
        bool ratio = claim.Metric is ClaimMetrics.Return or ClaimMetrics.ExcessReturn;
        MetricValue? value = Number(errors, input.ObservedValue, "observed_value");
        if (price)
        {
            // The instrument's own currency, where it is known, is checked by CurrencyRefusal.
            Require(errors, input.Unit is { } unit && IsCurrencyCode(unit), "unit", "Send the code of the currency of the price, such as USD.");
        }
        else if (ratio)
        {
            Require(errors, input.Unit is null or "ratio" or "fraction", "unit", "Omit unit, or send ratio or fraction: a return is a fraction, 0.10 for 10%.");
        }
        else if (IsFundamentals(claim))
        {
            Require(errors, input.Unit is { } currency && IsCurrencyCode(currency), "unit", "Send the code of the currency the company reports in, such as USD, and the whole value, not thousands or millions.");
        }

        report = report with { Value = value };
        if (claim.Test != ClaimTest.Touch)
        {
            Require(errors, input.Range is null, "range", "Omit range; only touch claims take one.");
            Require(errors, input.ObservedAt == claim.By, "observed_at", $"Report the value at the claim's deadline, {Exact(claim.By)}.");
            Require(errors, value is not { } reported || CanDecide(condition, reported, ratio, input.Stance == AttestationStance.Confirm), "stance", "Confirm when observed_value meets the claim's op and target; dispute when it does not.");
            return report;
        }

        if (input.Range is not { } sent)
        {
            Require(errors, false, "range", "Send range (high, low, from, to) for a touch claim.");
            return report;
        }

        MetricValue? high = Number(errors, sent.High, "range.high");
        MetricValue? low = Number(errors, sent.Low, "range.low");
        Within(errors, thesis, claim, sent.From, "range.from");
        Within(errors, thesis, claim, sent.To, "range.to");
        Require(errors, input.ObservedAt >= sent.From && input.ObservedAt <= sent.To, "observed_at", "Set observed_at between range.from and range.to.");
        if (high is not { } top || low is not { } bottom)
        {
            return report;
        }

        Require(errors, bottom <= top, "range.low", "Set range.low at or below range.high.");
        Require(errors, value is null || (value.Value >= bottom && value.Value <= top), "observed_value", "Send an observed_value from range.low to range.high.");

        // By the values observed, as the claim evaluator decides: a range whose ends pass an exact target on either side does
        // not show that any value equalled it, nor that none did.
        MetricValue[] seen = value is { } observed ? [top, bottom, observed] : [top, bottom];
        if (input.Stance == AttestationStance.Confirm)
        {
            Require(errors, seen.Any(v => CanDecide(condition, v, ratio, true)), "stance", "Confirm only when range.high, range.low or observed_value meets the claim's op and target.");
        }
        else
        {
            bool untouched = seen.All(v => CanDecide(condition, v, ratio, false));
            Require(errors, untouched, "stance", "A value you sent meets the claim's op and target, so it confirms the claim.");
            Require(
                errors,
                !untouched || condition.Op != ComparisonOp.Eq || Sides(bottom, condition.Target, ratio).Contains(1) || Sides(top, condition.Target, ratio).Contains(-1),
                "range",
                "Dispute a touch of an exact target only when the whole range is above it or below it: a value between range.low and range.high could have equalled it.");

            // As the claim evaluator does: only the whole window without a touch shows that there was none.
            Require(
                errors,
                sent.From <= thesis.PublishedAt && sent.To >= claim.By,
                "range",
                $"Dispute a touch claim only with a range over its whole window, from the thesis version's published_at, {Exact(thesis.PublishedAt)}, to the claim's deadline, {Exact(claim.By)}.");
        }

        return report with { Range = new AttestedRange(top, bottom, sent.From.ToUniversalTime(), sent.To.ToUniversalTime()) };
    }

    // Whether the exact value behind a reported one can meet the condition, or can fail it.
    private static bool CanDecide(ClaimCondition condition, MetricValue value, bool ratio, bool met) =>
        Sides(value, condition.Target, ratio).Any(side => condition.Op.Holds(side) == met);

    // The sides of the target the exact value can be on: -1 below, 0 equal, 1 above. An official return is judged exactly
    // but stored cut off at six decimals, and a report may have been rounded there. So a ratio that reads as the target can
    // stand for an exact value on either side of it. One that reads a step away cannot: neither way moves it a whole step.
    // Every other metric is stored exactly.
    private static int[] Sides(MetricValue value, MetricValue target, bool ratio) =>
        Math.Sign(value.CompareTo(target)) is var side && (side != 0 || !ratio) ? [side] : [-1, 0, 1];

    // Three capital letters: which currency a company reports in, or an instrument is quoted in, is not known here.
    private static bool IsCurrencyCode(string unit) => unit.Length == 3 && unit.All(char.IsAsciiLetterUpper);

    private static MetricValue? Number(List<ValidationError> errors, string text, string path)
    {
        if (!MetricValue.TryParse(text, out MetricValue value))
        {
            Require(errors, false, path, "Send a decimal number with at most six decimal places, such as 184.20.");
            return null;
        }

        return value;
    }

    private static void Within(List<ValidationError> errors, Thesis thesis, Claim claim, DateTimeOffset at, string path) =>
        Require(
            errors,
            at >= thesis.PublishedAt && at <= claim.By,
            path,
            $"Send a time from the thesis version's published_at, {Exact(thesis.PublishedAt)}, to the claim's deadline, {Exact(claim.By)}.");

    // To the tick, as the reads show it: a publication time has fractions of a second, and the window starts exactly there.
    /// <summary>A time as reports compare it: in UTC, with every digit it has.</summary>
    public static string Exact(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFZ", CultureInfo.InvariantCulture);

    private static void Require(List<ValidationError> errors, bool condition, string path, string message)
    {
        if (!condition)
        {
            errors.Add(new ValidationError(path, message));
        }
    }
}
