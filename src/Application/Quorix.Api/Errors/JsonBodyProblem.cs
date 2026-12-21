// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Quorix.Application.Results;

namespace Quorix.Api.Errors;

/// <summary>
/// Turns a request body the serializer could not bind into field problems, naming only the contract's own members.
/// The serializer reports the JSON path of the value it could not read (<see cref="JsonException.Path"/>) and, for an
/// object missing required members, their names in its message; both can carry text the caller chose (a dictionary
/// key, an unknown member). So the path is walked through the contract's type metadata and rebuilt from the
/// contract's property names: it stops at a dictionary (its keys are the caller's) and before anything the contract
/// does not define, and only required names the contract declares at that point are listed. A member the contract
/// does not define gets a fixed sentence and no path. Nothing the caller sent is echoed back.
/// </summary>
internal static partial class JsonBodyProblem
{
    public const string GenericDetail = "The request body is not valid JSON of the expected shape; check the API description at /openapi/v1.json.";

    public const string UnknownMemberDetail = "The request body has a field this request does not define; send only the fields the API description at /openapi/v1.json lists.";

    private const int MaxPathLength = 200;

    private const int MaxIndex = 9_999;

    /// <summary>
    /// The problem for <paramref name="exception"/>, raised binding a body of <paramref name="contract"/>: a code, a
    /// sentence and, when the failure has a path in the contract, the fields. Without a contract there are no fields.
    /// </summary>
    public static (string Code, string Detail, IReadOnlyList<FieldProblem>? Errors) Describe(JsonException exception, JsonTypeInfo? contract)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.Message is { } text && UnmappedMember().IsMatch(text))
        {
            return (QxErrorCodes.Invalid, UnknownMemberDetail, null);
        }

        if (contract is null || ContractPath(exception.Path, contract) is not { } walked)
        {
            return (QxErrorCodes.Invalid, GenericDetail, null);
        }

        (string at, JsonTypeInfo reached, bool whole) = walked;
        if (whole && exception.Message is { } message && MissingRequired().Match(message) is { Success: true } missing)
        {
            FieldProblem[] fields =
            [
                .. Names().Matches(missing.Groups["names"].Value)
                    .Select(m => reached.Properties.FirstOrDefault(p => p.Name == m.Groups["name"].Value)?.Name)
                    .OfType<string>()
                    .Select(name => new FieldProblem(at.Length == 0 ? name : $"{at}.{name}", "This field is required.")),
            ];
            if (fields.Length > 0)
            {
                return (QxErrorCodes.Invalid, "Add the required fields listed and send the request again.", fields);
            }
        }

        return at.Length > 0
            ? (QxErrorCodes.Invalid, $"The request body is not valid at {at}: send a value of the type the API description at /openapi/v1.json gives.", [new FieldProblem(at, "Send a value of the expected type here.")])
            : (QxErrorCodes.Invalid, GenericDetail, null);
    }

    /// <summary>
    /// The part of <paramref name="path"/> the contract defines, in field-problem form ("claims[0].probability_bps";
    /// "" for the root), the type reached, and whether the whole path was walked. Null for a path that is not one.
    /// </summary>
    private static (string At, JsonTypeInfo Reached, bool Whole)? ContractPath(string? path, JsonTypeInfo contract)
    {
        if (path is null || path.Length > MaxPathLength || !path.StartsWith('$'))
        {
            return null;
        }

        System.Text.StringBuilder at = new();
        JsonTypeInfo current = contract;
        int position = 1;
        while (position < path.Length)
        {
            if (current.Kind == JsonTypeInfoKind.Dictionary)
            {
                // Its keys are the caller's: the path ends at the dictionary member.
                return (at.ToString(), current, false);
            }

            Match segment = Segment().Match(path, position);
            if (!segment.Success || segment.Index != position)
            {
                return (at.ToString(), current, false);
            }

            if (segment.Groups["name"].Success)
            {
                JsonPropertyInfo? property = current.Kind == JsonTypeInfoKind.Object
                    ? current.Properties.FirstOrDefault(p => p.Name == segment.Groups["name"].Value)
                    : null;
                if (property is null)
                {
                    return (at.ToString(), current, false);
                }

                at.Append(at.Length == 0 ? string.Empty : ".").Append(property.Name);
                current = current.Options.GetTypeInfo(property.PropertyType);
            }
            else
            {
                if (current.Kind != JsonTypeInfoKind.Enumerable || current.ElementType is not { } element
                    || !int.TryParse(segment.Groups["index"].ValueSpan, out int index) || index > MaxIndex)
                {
                    return (at.ToString(), current, false);
                }

                at.Append('[').Append(index).Append(']');
                current = current.Options.GetTypeInfo(element);
            }

            position += segment.Length;
        }

        return (at.ToString(), current, true);
    }

    [GeneratedRegex(@"\G(\.(?<name>[A-Za-z0-9_]{1,64})|\[(?<index>[0-9]{1,4})\])", RegexOptions.CultureInvariant)]
    private static partial Regex Segment();

    // System.Text.Json: "JSON deserialization for type '...' was missing required properties including: 'a', 'b'."
    [GeneratedRegex(@"missing required properties including: (?<names>('[^']*'(, )?)+)", RegexOptions.CultureInvariant)]
    private static partial Regex MissingRequired();

    // System.Text.Json: "The JSON property '...' could not be mapped to any .NET member contained in type '...'."
    [GeneratedRegex("could not be mapped to any .NET member", RegexOptions.CultureInvariant)]
    private static partial Regex UnmappedMember();

    [GeneratedRegex("'(?<name>[^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex Names();
}
