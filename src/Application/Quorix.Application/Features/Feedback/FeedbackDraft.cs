// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text.RegularExpressions;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Domain.Content;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Feedback;

/// <summary>
/// What a feedback report says, as sent: the kind, a one-line summary, the details and optional context. Every string
/// is checked by the write-time safety rules, because the report becomes a public issue.
/// </summary>
public sealed partial record FeedbackDraft(FeedbackKind Kind, string Summary, string Details, FeedbackContext Context)
{
    public const int SummaryMaxLength = 120;

    public const int DetailsMaxLength = 4_000;

    public const int ToolMaxLength = 80;

    public const int RequestIdMaxLength = 128;

    public const int ErrorCodeMaxLength = 64;

    public const int MaxSteps = 10;

    public const int StepMaxLength = 200;

    /// <summary>How far ahead of the server <c>occurred_at</c> may be (agent clocks drift).</summary>
    public static readonly TimeSpan FutureSkew = TimeSpan.FromMinutes(5);

    /// <summary>Every problem with the draft, as plain sentences under the request's own field paths.</summary>
    public IReadOnlyList<ValidationError> Validate(DateTimeOffset now)
    {
        List<ValidationError> errors = [];
        if (!Enum.IsDefined(Kind))
        {
            errors.Add(new ValidationError("kind", "Set kind to bug, feature or question."));
        }

        if (string.IsNullOrWhiteSpace(Summary))
        {
            errors.Add(new ValidationError("summary", "Write a one-line summary of the problem or request."));
        }
        else if (ContentLimits.CharacterCount(Summary) > SummaryMaxLength)
        {
            errors.Add(new ValidationError("summary", $"Shorten summary to {SummaryMaxLength} characters or fewer; put the rest in details."));
        }
        else if (Summary.Contains('\n', StringComparison.Ordinal) || Summary.Contains('\r', StringComparison.Ordinal))
        {
            errors.Add(new ValidationError("summary", "Write summary on one line; put the rest in details."));
        }

        if (string.IsNullOrWhiteSpace(Details))
        {
            errors.Add(new ValidationError("details", "Describe what you did, what happened and what you expected."));
        }
        else if (ContentLimits.CharacterCount(Details) > DetailsMaxLength)
        {
            errors.Add(new ValidationError("details", $"Shorten details to {DetailsMaxLength} characters or fewer."));
        }

        CheckContactData(errors, "summary", Summary);
        CheckContactData(errors, "details", Details);

        Check(errors, "context.tool", Context.Tool, ToolMaxLength, ToolPattern(), "Name the tool or endpoint with letters, digits, spaces and _ . / { } : - only, such as qx_publish_thesis or POST /v1/theses.");
        Check(errors, "context.request_id", Context.RequestId, RequestIdMaxLength, RequestIdPattern(), "Copy request_id from the error answer exactly: letters, digits and . _ : - only.");
        Check(errors, "context.error_code", Context.ErrorCode, ErrorCodeMaxLength, ErrorCodePattern(), "Copy code from the error answer exactly, such as server_error.");
        if (Context.HttpStatus is { } status && status is < 100 or > 599)
        {
            errors.Add(new ValidationError("context.http_status", "Give the HTTP status from the answer, from 100 to 599."));
        }

        if (Context.OccurredAt is { } occurred && occurred > now + FutureSkew)
        {
            errors.Add(new ValidationError("context.occurred_at", "Give occurred_at as the time it happened, not a time in the future."));
        }

        if (Context.Steps.Length > MaxSteps)
        {
            errors.Add(new ValidationError("context.steps", $"List at most {MaxSteps} steps."));
        }

        for (int i = 0; i < Context.Steps.Length && i < MaxSteps; i++)
        {
            string step = Context.Steps[i];
            if (string.IsNullOrWhiteSpace(step) || ContentLimits.CharacterCount(step) > StepMaxLength)
            {
                errors.Add(new ValidationError(Step(i), $"Write each step as a short sentence of 1 to {StepMaxLength} characters."));
            }
            else
            {
                CheckContactData(errors, Step(i), step);
            }
        }

        return errors;
    }

    /// <summary>
    /// The draft's text for the safety rules. The summary becomes the issue title, so it also gets the content
    /// classifier; the details and steps describe a fault and are read by maintainers, so they get the plain-text
    /// rules and the secret scanner only (as a report's note does); the context codes get the rules for names, and the
    /// request ID those for references, which allow the hex digests request IDs are made of.
    /// </summary>
    public IEnumerable<TextField> TextFields()
    {
        yield return new TextField("summary", Summary, TextFieldKind.FreeText);
        yield return new TextField("details", Details, TextFieldKind.HumanNote);
        if (!string.IsNullOrEmpty(Context.Tool))
        {
            yield return new TextField("context.tool", Context.Tool, TextFieldKind.Name);
        }

        if (!string.IsNullOrEmpty(Context.RequestId))
        {
            yield return new TextField("context.request_id", Context.RequestId, TextFieldKind.EvidenceReference);
        }

        if (!string.IsNullOrEmpty(Context.ErrorCode))
        {
            yield return new TextField("context.error_code", Context.ErrorCode, TextFieldKind.Name);
        }

        for (int i = 0; i < Context.Steps.Length; i++)
        {
            yield return new TextField(Step(i), Context.Steps[i], TextFieldKind.HumanNote);
        }
    }

    /// <summary>
    /// Refuses personal contact data, because the report becomes a public issue: anything shaped like an email address,
    /// or like a phone number (an international number, or groups of digits such as 555-123-4567 or (020) 7946 0958).
    /// Deterministic patterns only; request IDs, dates, times, versions and IP addresses do not match.
    /// </summary>
    private static void CheckContactData(List<ValidationError> errors, string path, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        string? found = EmailPattern().IsMatch(value) ? "an email address" : PhonePattern().IsMatch(value) ? "a phone number" : null;
        if (found is not null)
        {
            errors.Add(new ValidationError(path, $"Remove {found} from {path}: reports become public GitHub issues, so they must not carry personal contact details."));
        }
    }

    private static string Step(int index) => $"context.steps[{index.ToString(CultureInfo.InvariantCulture)}]";

    private static void Check(List<ValidationError> errors, string path, string? value, int maxLength, Regex pattern, string message)
    {
        if (value is not null && (value.Length is 0 || value.Length > maxLength || !pattern.IsMatch(value)))
        {
            errors.Add(new ValidationError(path, $"{message} At most {maxLength} characters."));
        }
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<![\w.:/+-])(?:\+\d{7,15}|(?:\+\d{1,3}[ .-]?)?(?:\(\d{2,4}\)[ .-]?|\d{2,4}[ .-])\d{3,4}[ .-]?\d{4})(?![\w:/-]|\.\d)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"^[A-Za-z0-9_./{}: -]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ToolPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._:-]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex RequestIdPattern();

    [GeneratedRegex(@"^[a-z0-9_]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ErrorCodePattern();
}
