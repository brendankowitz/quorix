// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Quorix.Api.Contracts;

/// <summary>
/// Copies the contracts' descriptive annotations (<see cref="DescriptionAttribute"/>, <see cref="RangeAttribute"/>,
/// <see cref="MaxLengthAttribute"/>, <see cref="LengthAttribute"/>, <see cref="AllowedValuesAttribute"/> and
/// <see cref="RegularExpressionAttribute"/> on properties) into exported JSON Schemas, so the MCP input schemas
/// say what the OpenAPI document says. The annotations validate nothing: the Application validators remain the
/// contract, and these only describe them.
/// </summary>
internal static class ContractSchemaAnnotations
{
    /// <summary>A <see cref="JsonSchemaExporterOptions.TransformSchemaNode"/> callback.</summary>
    public static JsonNode Apply(JsonSchemaExporterContext context, JsonNode schema)
    {
        if (context.PropertyInfo?.AttributeProvider is not MemberInfo member || schema is not JsonObject node)
        {
            return schema;
        }

        bool array = IsArray(node);
        foreach (Attribute attribute in member.GetCustomAttributes(inherit: true).OfType<Attribute>())
        {
            switch (attribute)
            {
                case DescriptionAttribute { Description: { Length: > 0 } text }:
                    node["description"] = text;
                    break;
                case RangeAttribute range:
                    node["minimum"] = Number(range.Minimum);
                    node["maximum"] = Number(range.Maximum);
                    break;
                case LengthAttribute length:
                    node[array ? "minItems" : "minLength"] = length.MinimumLength;
                    node[array ? "maxItems" : "maxLength"] = length.MaximumLength;
                    break;
                case MaxLengthAttribute max:
                    node[array ? "maxItems" : "maxLength"] = max.Length;
                    break;
                case AllowedValuesAttribute allowed:
                    node["enum"] = new JsonArray([.. allowed.Values.Select(v => JsonValue.Create(Convert.ToString(v, CultureInfo.InvariantCulture)))]);
                    break;
                case RegularExpressionAttribute pattern:
                    node["pattern"] = pattern.Pattern;
                    break;
            }
        }

        return node;
    }

    /// <summary>
    /// An OpenAPI schema transformer for what ASP.NET Core's generator does not map itself: <see cref="AllowedValuesAttribute"/>
    /// as <c>enum</c>. It maps the others (description, range, lengths, pattern) from the same attributes.
    /// </summary>
    public static Task TransformOpenApiAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        if (context.JsonPropertyInfo?.AttributeProvider is MemberInfo member
            && member.GetCustomAttribute<AllowedValuesAttribute>() is { } allowed)
        {
            schema.Enum = [.. allowed.Values.Select(v => (JsonNode)JsonValue.Create(Convert.ToString(v, CultureInfo.InvariantCulture))!)];
        }

        return Task.CompletedTask;
    }

    private static bool IsArray(JsonObject node) => node["type"] switch
    {
        JsonValue value => value.TryGetValue(out string? type) && type == "array",
        JsonArray types => types.Any(t => t is JsonValue v && v.TryGetValue(out string? type) && type == "array"),
        _ => false,
    };

    private static JsonValue Number(object bound) => bound switch
    {
        int value => JsonValue.Create(value),
        long value => JsonValue.Create(value),
        _ => JsonValue.Create(Convert.ToDouble(bound, CultureInfo.InvariantCulture)),
    };
}
