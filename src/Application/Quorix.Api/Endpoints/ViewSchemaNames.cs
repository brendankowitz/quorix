// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Quorix.Application.Views;

namespace Quorix.Api.Endpoints;

/// <summary>
/// The OpenAPI document describes schemas with the agent API's snake_case names; the view DTOs are sent
/// camelCase (<see cref="ViewEndpoints.Json"/>). This renames their properties so the document matches
/// what the view endpoints return. It works on the finished document: renaming one schema while the framework is still
/// walking it hides its nested schemas from the walk. A view may hold only types of the views' own namespace, because a
/// type shared with the agent API has one schema and two spellings.
/// </summary>
internal static class ViewSchemaNames
{
    private static readonly Type[] ViewTypes = [.. typeof(MarketMapView).Assembly.GetExportedTypes().Where(t => t.Namespace == typeof(MarketMapView).Namespace)];

    public static Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (Type type in ViewTypes)
        {
            if (document.Components?.Schemas?.TryGetValue(type.Name, out IOpenApiSchema? found) != true || found is not OpenApiSchema { Properties: { } properties } schema)
            {
                continue;
            }

            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                string snake = JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);
                string camel = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                if (camel != snake && properties.Remove(snake, out IOpenApiSchema? value))
                {
                    properties[camel] = value;
                    if (schema.Required?.Remove(snake) == true)
                    {
                        schema.Required.Add(camel);
                    }
                }
            }
        }

        return Task.CompletedTask;
    }
}
