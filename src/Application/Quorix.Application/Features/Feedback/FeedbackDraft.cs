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

    /// <summary>A request ID is the request's W3C trace ID: 32 lower-case hex digits, as every error answer carries it.</summary>
    public const int RequestIdLength = 32;

    public const int ErrorCodeMaxLength = 64;

    public const int MaxSteps = 10;

    public const int StepMaxLength = 200;

    /// <summary>How many times a contact-data check that timed out is run before the text is refused as too complex.</summary>
    private const int ContactCheckAttempts = 2;

    /// <summary>How far ahead of the server <c>occurred_at</c> may be (agent clocks drift).</summary>
    public static readonly TimeSpan FutureSkew = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Every problem with the draft, as plain sentences under the request's own field paths. Every field the public
    /// issue shows either passes the contact-data check (summary, details, steps) or must be one of the server's own
    /// strings or formats: <c>context.tool</c> a tool name or route from <paramref name="vocabulary"/>,
    /// <c>context.error_code</c> one of its error codes, <c>context.request_id</c> a W3C trace ID, and the status and
    /// time are numbers.
    /// </summary>
    public IReadOnlyList<ValidationError> Validate(DateTimeOffset now, IServerVocabulary vocabulary)
    {
        ArgumentNullException.ThrowIfNull(vocabulary);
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

        if (Context.Tool is { } tool && (tool.Length is 0 or > ToolMaxLength || !vocabulary.IsTool(tool)))
        {
            errors.Add(new ValidationError("context.tool", "Name a Quorix MCP tool exactly, such as qx_publish_thesis, or a route as the API documents it, such as POST /v1/theses or POST /v1/theses/{thesisId}/revise; leave it out if neither fits and say it in details."));
        }

        if (Context.RequestId is { } requestId && !IsRequestId(requestId))
        {
            errors.Add(new ValidationError("context.request_id", $"Copy request_id from the error answer exactly: {RequestIdLength} lower-case hex digits."));
        }

        if (Context.ErrorCode is { } errorCode && (errorCode.Length is 0 or > ErrorCodeMaxLength || !vocabulary.IsErrorCode(errorCode)))
        {
            errors.Add(new ValidationError("context.error_code", "Copy code (or the OAuth error) from the error answer exactly, such as server_error; leave it out if the answer had none."));
        }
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
    /// Refuses personal contact data, because the report becomes a public issue. This is a best-effort guard with
    /// deterministic patterns, not a guarantee: maintainers can still edit or delete a published issue. It catches
    /// anything shaped like an email address (any non-blank local part, or a quoted one, then an ASCII or full-width
    /// at sign, then a dotted domain whose last label holds a letter) or like a phone number: a + or 00 international prefix, or a 1 to 3 digit country code followed by a
    /// separator, then digit groups separated by spaces, dots or hyphens, with the area code optionally in parentheses
    /// (555-123-4567, 1-555-123-4567, (555) 123-4567, 555.123.4567, +44 20 7946 0958, 0044 20 7946 0958,
    /// +44 (0)20 7946 0958), or + and 7 to 15 digits. Request IDs, dates, times, versions, IP addresses, @handles and
    /// counts do not match, nor do package versions such as react@18.2.0. Not caught, on purpose: spelled-out addresses
    /// ("name [at] host"), an address on a host without a dot or with an all-digit last label, a
    /// bare run of digits without + (indistinguishable from IDs and counts), and national formats other than the
    /// groups above (such as French pairs).
    /// </summary>
    private static void CheckContactData(List<ValidationError> errors, string path, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        bool? email = Matches(EmailPattern(), value);
        bool? phone = email == false ? Matches(PhonePattern(), value) : false;
        if (email is null || phone is null)
        {
            errors.Add(new ValidationError(path, $"{path} is too complex to check for contact details; shorten it and write plain prose."));
        }
        else if (email.Value)
        {
            errors.Add(new ValidationError(path, $"Remove an email address from {path}: reports become public GitHub issues, so they must not carry personal contact details."));
        }
        else if (phone.Value)
        {
            errors.Add(new ValidationError(path, $"Remove a phone number from {path}: reports become public GitHub issues, so they must not carry personal contact details. If it is not one, separate the numbers with commas."));
        }
    }

    // The match timeout is wall-clock time, so a stalled thread (a garbage collection, or more busy threads than
    // cores) can trip it on input the patterns scan in well under a millisecond. As in SafetyBehavior, a timed-out
    // check runs once more: a stall rarely repeats, while input that is truly too costly times out again and is
    // refused as too complex to check (null), never let through.
    private static bool? Matches(Regex pattern, string value)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return pattern.IsMatch(value);
            }
            catch (RegexMatchTimeoutException) when (attempt < ContactCheckAttempts)
            {
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }
    }

    /// <summary>A W3C trace ID: 32 lower-case hex digits, not all zero.</summary>
    private static bool IsRequestId(string value) =>
        value.Length == RequestIdLength && value.All(char.IsAsciiHexDigitLower) && value.Any(c => c != '0');

    private static string Step(int index) => $"context.steps[{index.ToString(CultureInfo.InvariantCulture)}]";

    // Broad on purpose: a local part (any run of characters that are not whitespace, an at sign, a quote or a bracket,
    // or a quoted string), an at sign (ASCII or full-width), and a domain of two or more dotted labels whose last label
    // holds a letter. Trailing punctuation is not part of a label, so "mail a@b.org." still matches. A local part starts
    // only after whitespace, an at sign, a bracket or a quote (the lookbehind), so the scan stays linear on long input.
    // Not matched: @handles (no local part), user@host (no dot), and package versions such as react@18.2.0 or
    // @types/node@20.1.0 (the last label is all digits). The domain is atomic, and the letter check looks back over
    // the last label only.
    [GeneratedRegex(
        @"(?<![^\s@\uFF20<>()\[\]""])"
            + @"(?:""[^""\r\n]{1,64}""|[^\s@\uFF20<>()\[\]""]+)"
            + @"[@\uFF20]"
            + @"(?>[\p{L}\p{M}\p{N}-]+(?:\.[\p{L}\p{M}\p{N}-]+)+)"
            + @"(?<=\.[\p{N}-]*[\p{L}\p{M}][\p{L}\p{M}\p{N}-]*)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 100)]
    private static partial Regex EmailPattern();

    // Body: an area code (optionally in parentheses) and two groups, such as 555-123-4567 or (020) 7946 0958.
    // Branch 1: + and 7 to 15 digits. Branch 2: a + or 00 prefix, then an optional (0), then the body. Branch 3: an
    // optional 1 to 3 digit country code and a separator, then the body. The lookbehinds keep a number from starting
    // inside a word, a version, a time, a path or an IP address; a + may follow a colon (tel:+1...).
    // The lookahead keeps it from ending inside one (a sentence's full stop is fine).
    [GeneratedRegex(
        @"(?:(?<![\w+])\+\d{7,15}"
            + @"|(?:(?<![\w+])\+|(?<![\w.:/+-])00)\d{1,3}[\x20.-]?(?:\(0\)\x20?)?(?:\(\d{1,4}\)[\x20.-]?|\d{1,4}[\x20.-])\d{3,4}[\x20.-]?\d{3,4}"
            + @"|(?<![\w.:/+-])(?:\d{1,3}[\x20.-])?(?:\(\d{2,4}\)[\x20.-]?|\d{2,4}[\x20.-])\d{3,4}[\x20.-]?\d{4})"
            + @"(?![\w:/-]|\.\d)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 100)]
    private static partial Regex PhonePattern();

}
