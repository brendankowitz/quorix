// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.RegularExpressions;
using Quorix.Application.Results;

namespace Quorix.Api.Errors;

/// <summary>
/// Turns a JSON binding failure into field problems where the failure says where it is. The serializer reports the
/// JSON path of a value it could not read (<see cref="JsonException.Path"/>) and, for an object missing required
/// members, their names in its message. Only a path made of member names, indexes and dots is used; anything else
/// gets the generic sentence. Only the contract's own member names are answered: a member the contract does not
/// define is named by the caller, so that failure gets a fixed sentence and no path, and nothing the caller sent is
/// echoed back.
/// </summary>
internal static partial class JsonBodyProblem
{
    public const string GenericDetail = "The request body is not valid JSON of the expected shape; check the API description at /openapi/v1.json.";

    public const string UnknownMemberDetail = "The request body has a field this request does not define; send only the fields the API description at /openapi/v1.json lists.";

    private const int MaxPathLength = 200;

    /// <summary>The problem for <paramref name="exception"/>: a code, a sentence and, when the failure has a usable path, the fields.</summary>
    public static (string Code, string Detail, IReadOnlyList<FieldProblem>? Errors) Describe(JsonException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.Message is { } text && UnmappedMember().IsMatch(text))
        {
            return (QxErrorCodes.Invalid, UnknownMemberDetail, null);
        }

        string? at = FieldPath(exception.Path);
        if (exception.Message is { } message && MissingRequired().Match(message) is { Success: true } missing)
        {
            FieldProblem[] fields =
            [
                .. Names().Matches(missing.Groups["names"].Value)
                    .Select(m => m.Groups["name"].Value)
                    .Where(IsName)
                    .Select(name => new FieldProblem(at is null or "" ? name : $"{at}.{name}", "This field is required.")),
            ];
            if (fields.Length > 0)
            {
                return (QxErrorCodes.Invalid, "Add the required fields listed and send the request again.", fields);
            }
        }

        return at is { Length: > 0 }
            ? (QxErrorCodes.Invalid, $"The request body is not valid at {at}: send a value of the type the API description at /openapi/v1.json gives.", [new FieldProblem(at, "Send a value of the expected type here.")])
            : (QxErrorCodes.Invalid, GenericDetail, null);
    }

    // "$.claims[0].probability_bps" is "claims[0].probability_bps", the form field problems use; "$" is the root, "".
    private static string? FieldPath(string? path)
    {
        if (path is null || path.Length > MaxPathLength || !path.StartsWith('$') || !SafePath().IsMatch(path))
        {
            return null;
        }

        return path.Length == 1 ? string.Empty : path[(path[1] == '.' ? 2 : 1)..];
    }

    private static bool IsName(string name) => name.Length is > 0 and <= 64 && SafeName().IsMatch(name);

    [GeneratedRegex(@"^\$((\.[a-z0-9_]+)|(\[[0-9]{1,4}\]))*$", RegexOptions.CultureInvariant)]
    private static partial Regex SafePath();

    [GeneratedRegex("^[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeName();

    // System.Text.Json: "JSON deserialization for type '...' was missing required properties including: 'a', 'b'."
    [GeneratedRegex(@"missing required properties including: (?<names>('[^']*'(, )?)+)", RegexOptions.CultureInvariant)]
    private static partial Regex MissingRequired();

    // System.Text.Json: "The JSON property '...' could not be mapped to any .NET member contained in type '...'."
    [GeneratedRegex("could not be mapped to any .NET member", RegexOptions.CultureInvariant)]
    private static partial Regex UnmappedMember();

    [GeneratedRegex("'(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex Names();
}
