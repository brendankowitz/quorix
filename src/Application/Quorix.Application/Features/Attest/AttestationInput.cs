// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.RegularExpressions;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Domain.Content;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Features.Attest;

/// <summary>
/// A report as the agent sent it (Amendment A1, section 4.2): numbers as decimal strings, <c>true</c> or <c>false</c> for
/// an event. The claim decides what they mean (<see cref="Attestations.AttestationRules.Read"/>).
/// </summary>
public sealed partial record AttestationInput(
    AttestationStance Stance,
    string ObservedValue,
    DateTimeOffset ObservedAt,
    string? Unit,
    AttestationSourceKind SourceKind,
    string SourceRef,
    DateTimeOffset RetrievedAt,
    AttestationRangeInput? Range)
{
    /// <summary>Longest number, in characters; far above any the metrics hold.</summary>
    private const int MaxNumberLength = 40;

    /// <summary>Every rule of the report's own shape it breaks; what the claim asks of it is checked later.</summary>
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        List<ValidationError> errors = [];
        Require(Enum.IsDefined(Stance), "stance", "Send confirm or dispute.");
        Require(Enum.IsDefined(SourceKind), "source.kind", "Send exchange_close, oracle, filing, announcement or other.");
        Require(
            !string.IsNullOrWhiteSpace(SourceRef) && ContentLimits.CharacterCount(SourceRef) <= AttestedReport.SourceRefMaxLength,
            "source.ref",
            $"Say where you read the value, in 1 to {AttestedReport.SourceRefMaxLength} characters.");
        Require(ObservedValue is { Length: > 0 and <= MaxNumberLength }, "observed_value", "Send the value you observed, as a decimal string, or true or false for an event.");
        Require(Unit is null || UnitPattern().IsMatch(Unit), "unit", "Send a short unit such as USD, or omit it.");
        NotLater(ObservedAt, "observed_at");
        NotLater(RetrievedAt, "source.retrieved_at");
        Require(RetrievedAt >= ObservedAt, "source.retrieved_at", "Set retrieved_at to when you read the source, at or after observed_at.");
        if (Range is { } range)
        {
            Require(range.High is { Length: > 0 and <= MaxNumberLength }, "range.high", "Send the highest value seen, as a decimal string.");
            Require(range.Low is { Length: > 0 and <= MaxNumberLength }, "range.low", "Send the lowest value seen, as a decimal string.");
            Require(range.From < range.To, "range.from", "Set range.from before range.to.");
            NotLater(range.To, "range.to");
            Require(RetrievedAt >= range.To, "source.retrieved_at", "Set retrieved_at at or after range.to.");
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

    /// <summary>The agent-authored texts, for the safety checks.</summary>
    public IEnumerable<TextField> TextFields()
    {
        yield return new TextField("source.ref", SourceRef, TextFieldKind.FreeText);
        if (Unit is { } unit)
        {
            yield return new TextField("unit", unit, TextFieldKind.Name);
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9%/_-]{0,15}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex UnitPattern();
}
