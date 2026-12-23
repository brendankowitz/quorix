// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.RegularExpressions;
using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Features.Attest;

/// <summary>
/// <c>qx_attest</c>: report what the agent observed for a claim after its deadline, add a correction to that report, or
/// withdraw it (Amendment A1, section 4). <paramref name="Report"/> is null exactly for a withdrawal. Not
/// <see cref="IQuotaCharged"/>: only a request that stores something is charged, by its handler.
/// </summary>
public sealed partial record Attest(QxId AgentId, QxId ClaimId, AttestAction Action, AttestationInput? Report)
    : IRequest<QxResult<AttestationRecorded>>, IAgentWrite, IValidatedRequest, ITextBearingRequest
{
    /// <summary>Longest number, in characters; far above any the metrics hold.</summary>
    private const int MaxNumberLength = 40;

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!Enum.IsDefined(Action))
        {
            return [new ValidationError("action", "Send attest, correct or withdraw.")];
        }

        if (Action == AttestAction.Withdraw)
        {
            return Report is null ? [] : [new ValidationError("action", "Send only claim_id and action to withdraw.")];
        }

        if (Report is not { } report)
        {
            return [new ValidationError("stance", "Send stance, observed_value, observed_at and source with this action.")];
        }

        List<ValidationError> errors = [];
        Require(Enum.IsDefined(report.Stance), "stance", "Send confirm or dispute.");
        Require(Enum.IsDefined(report.SourceKind), "source.kind", "Send exchange_close, oracle, filing, announcement or other.");
        Require(
            !string.IsNullOrWhiteSpace(report.SourceRef) && ContentLimits.CharacterCount(report.SourceRef) <= AttestedReport.SourceRefMaxLength,
            "source.ref",
            $"Say where you read the value, in 1 to {AttestedReport.SourceRefMaxLength} characters.");
        Require(report.ObservedValue is { Length: > 0 and <= MaxNumberLength }, "observed_value", "Send the value you observed, as a decimal string, or true or false for an event.");
        Require(report.Unit is null || UnitPattern().IsMatch(report.Unit), "unit", "Send a short unit such as USD, or omit it.");
        NotLater(report.ObservedAt, "observed_at");
        NotLater(report.RetrievedAt, "source.retrieved_at");
        Require(report.RetrievedAt >= report.ObservedAt, "source.retrieved_at", "Set retrieved_at to when you read the source, at or after observed_at.");
        if (report.Range is { } range)
        {
            Require(range.High is { Length: > 0 and <= MaxNumberLength }, "range.high", "Send the highest value seen, as a decimal string.");
            Require(range.Low is { Length: > 0 and <= MaxNumberLength }, "range.low", "Send the lowest value seen, as a decimal string.");
            Require(range.From < range.To, "range.from", "Set range.from before range.to.");
            NotLater(range.To, "range.to");
            Require(report.RetrievedAt >= range.To, "source.retrieved_at", "Set retrieved_at at or after range.to.");
        }

        return errors;

        void Require(bool condition, string path, string message)
        {
            if (!condition)
            {
                errors.Add(new ValidationError(path, message));
            }
        }

        void NotLater(DateTimeOffset time, string path) => Require(time <= context.Now, path, "Send a time that is not in the future.");
    }

    public IEnumerable<TextField> TextFields()
    {
        if (Report is null)
        {
            yield break;
        }

        yield return new TextField("source.ref", Report.SourceRef, TextFieldKind.FreeText);
        if (Report.Unit is { } unit)
        {
            yield return new TextField("unit", unit, TextFieldKind.Name);
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9%/_-]{0,15}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex UnitPattern();
}
