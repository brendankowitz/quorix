// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Quorix.Application.Views;

namespace Quorix.Api.Endpoints;

/// <summary>
/// The OpenAPI document describes schemas with the agent API's snake_case names; the view DTOs are sent
/// camelCase (<see cref="ViewEndpoints.Json"/>). This renames their properties so the document matches
/// what the view endpoints return.
/// </summary>
internal static class ViewSchemaNames
{
    private static readonly string ViewNamespace = typeof(MarketMapView).Namespace!;

    public static Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        if (context.JsonTypeInfo.Type.Namespace != ViewNamespace || schema.Properties is not { Count: > 0 } properties)
        {
            return Task.CompletedTask;
        }

        foreach (System.Text.Json.Serialization.Metadata.JsonPropertyInfo property in context.JsonTypeInfo.Properties)
        {
            string clrName = (property.AttributeProvider as System.Reflection.MemberInfo)?.Name ?? property.Name;
            string camel = JsonNamingPolicy.CamelCase.ConvertName(clrName);
            if (camel != property.Name && properties.Remove(property.Name, out IOpenApiSchema? value))
            {
                properties[camel] = value;
                if (schema.Required?.Remove(property.Name) == true)
                {
                    schema.Required.Add(camel);
                }
            }
        }

        return Task.CompletedTask;
    }
}
