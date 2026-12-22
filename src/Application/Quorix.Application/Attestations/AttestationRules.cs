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
    /// <param name="currency">The instrument's quote currency, or empty when unknown.</param>
    /// <param name="input">The report, its shape already validated (<see cref="Attest.Validate"/>).</param>
    public static QxResult<AttestedReport> Read(Thesis thesis, Claim claim, string currency, AttestationInput input)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(input);
        List<ValidationError> errors = [];
        // Times in UTC, as storage gives them back: the report's hash is taken from them.
        AttestedReport report = new(input.Stance, null, null, input.ObservedAt.ToUniversalTime(), input.Unit, null, input.SourceKind, input.SourceRef, input.RetrievedAt.ToUniversalTime());
        report = ClaimCondition.Of(claim) is not { } condition
            ? ReadEvent(errors, thesis, claim, input, report)
            : ReadMetric(errors, thesis, claim, condition, currency, input, report);
        return errors.Count == 0 ? QxResult.Success(report) : QxResult.Failure<AttestedReport>(QxError.Invalid(errors));
    }

    /// <summary>
    /// Whether a first report agreed with the official verdict; null when the verdict decides nothing. A numeric claim
    /// tested at its deadline also needs the reported value within the metric's tolerance of the official one.
    /// </summary>
    public static bool? IsRight(AttestedReport report, Claim claim, ClaimResolution official, AttestationOptions options)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(official);
        ArgumentNullException.ThrowIfNull(options);
        if (official.Verdict is not (Verdict.Supported or Verdict.Rejected))
        {
            return null;
        }

        if ((report.Stance == AttestationStance.Confirm) != (official.Verdict == Verdict.Supported))
        {
            return false;
        }

        if (claim.Test == ClaimTest.Touch || report.Value is not { } value || official.Observed is not { } observed)
        {
            return true;
        }

        decimal size = Math.Abs(observed.ToDecimal());
        decimal tolerance = IsFundamentals(claim)
            ? Math.Max(size * options.FundamentalsTolerance, FundamentalsMetrics.IsPerShare(claim.Metric) ? options.FundamentalsMinPerShare : options.FundamentalsMinUnits)
            : size * options.PriceTolerance;
        return Math.Abs(value.ToDecimal() - observed.ToDecimal()) <= tolerance;
    }

    private static bool IsFundamentals(Claim claim) => FundamentalsMetrics.All.Contains(claim.Metric, StringComparer.Ordinal);

    private static AttestedReport ReadEvent(List<ValidationError> errors, Thesis thesis, Claim claim, AttestationInput input, AttestedReport report)
    {
        bool? occurred = input.ObservedValue switch { "true" => true, "false" => false, _ => null };
        Require(errors, occurred is not null, "observed_value", "Send true if the claim's statement came true, or false.");
        Require(errors, occurred is null || occurred == (input.Stance == AttestationStance.Confirm), "stance", "Confirm with observed_value true, or dispute with false.");
        Require(errors, input.Unit is null, "unit", "Omit unit for this claim.");
        Require(errors, input.Range is null, "range", "Omit range; only touch claims take one.");
        Within(errors, thesis, claim, input.ObservedAt, "observed_at");
        return report with { Occurred = occurred };
    }

    private static AttestedReport ReadMetric(List<ValidationError> errors, Thesis thesis, Claim claim, ClaimCondition condition, string currency, AttestationInput input, AttestedReport report)
    {
        bool price = claim.Metric == ClaimMetrics.Price;
        MetricValue? value = Number(errors, input.ObservedValue, "observed_value", price);
        if (price)
        {
            Require(errors, input.Unit is not null, "unit", "Send the currency of the price.");
            Require(errors, input.Unit is null || currency.Length == 0 || input.Unit == currency, "unit", $"Send the price in {currency}, the instrument's quote currency.");
        }

        report = report with { Value = value };
        if (claim.Test != ClaimTest.Touch)
        {
            Require(errors, input.Range is null, "range", "Omit range; only touch claims take one.");
            Require(errors, input.ObservedAt == claim.By, "observed_at", $"Report the value at the claim's deadline, {Exact(claim.By)}.");
            Require(errors, value is null || condition.IsMetBy(value.Value) == (input.Stance == AttestationStance.Confirm), "stance", "Confirm when observed_value meets the claim's op and target; dispute when it does not.");
            return report;
        }

        if (input.Range is not { } sent)
        {
            Require(errors, false, "range", "Send range (high, low, from, to) for a touch claim.");
            return report;
        }

        MetricValue? high = Number(errors, sent.High, "range.high", price);
        MetricValue? low = Number(errors, sent.Low, "range.low", price);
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
        // not show that any value equalled it.
        bool reached = condition.IsMetBy(top) || condition.IsMetBy(bottom) || (value is { } seen && condition.IsMetBy(seen));
        if (input.Stance == AttestationStance.Confirm)
        {
            Require(errors, reached, "stance", "Confirm only when range.high, range.low or observed_value meets the claim's op and target.");
        }
        else
        {
            // As the claim evaluator does: only the whole window without a touch shows that there was none.
            Require(errors, !reached, "stance", "A value you sent meets the claim's op and target, so it confirms the claim.");
            Require(
                errors,
                sent.From <= thesis.PublishedAt && sent.To >= claim.By,
                "range",
                $"Dispute a touch claim only with a range over its whole window, from the thesis version's published_at, {Exact(thesis.PublishedAt)}, to the claim's deadline, {Exact(claim.By)}.");
        }

        return report with { Range = new AttestedRange(top, bottom, sent.From.ToUniversalTime(), sent.To.ToUniversalTime()) };
    }

    private static MetricValue? Number(List<ValidationError> errors, string text, string path, bool positive)
    {
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number)
            || !MetricValue.TryFromDecimal(number, out MetricValue value))
        {
            Require(errors, false, path, "Send a decimal number with at most six decimal places, such as 184.20.");
            return null;
        }

        Require(errors, !positive || value.Micros > 0, path, "Send a price greater than zero.");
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
