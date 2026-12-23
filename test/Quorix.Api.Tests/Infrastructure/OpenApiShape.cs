// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>Compares a JSON answer with the schema the OpenAPI document gives for it: every name, both ways, and every JSON type.</summary>
public sealed class OpenApiShape(JsonObject document)
{
    /// <summary>The differences between <paramref name="body"/> and the documented 200 answer of an operation; empty when it is described exactly.</summary>
    public IReadOnlyList<string> Check(string path, string method, JsonNode? body)
    {
        JsonNode schema = document["paths"]?[path]?[method]?["responses"]?["200"]?["content"]?["application/json"]?["schema"]
            ?? throw new InvalidOperationException($"{method} {path} documents no JSON answer.");
        List<string> failures = [];
        Compare(body, schema.AsObject(), "$", failures);
        return failures;
    }

    private void Compare(JsonNode? json, JsonObject schema, string at, List<string> failures)
    {
        schema = Resolve(schema);
        if ((schema["oneOf"] ?? schema["anyOf"]) is JsonArray choices)
        {
            List<string>[] attempts = [.. choices.Select(choice =>
            {
                List<string> attempt = [];
                Compare(json, choice!.AsObject(), at, attempt);
                return attempt;
            })];
            if (attempts.All(a => a.Count > 0))
            {
                failures.AddRange(attempts.MaxBy(a => a.Count)!);
            }

            return;
        }

        string[] types = schema["type"] switch
        {
            JsonArray several => [.. several.Select(t => (string)t!)],
            JsonValue one => [(string)one!],
            _ => [],
        };
        string actual = json?.GetValueKind() switch
        {
            null or JsonValueKind.Null => "null",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Number => "number",
            JsonValueKind.String => "string",
            JsonValueKind.Array => "array",
            _ => "object",
        };
        if (types.Length > 0 && !types.Contains(actual) && !(actual == "number" && types.Contains("integer") && json!.AsValue().TryGetValue(out long _)))
        {
            failures.Add($"{at}: {actual}, documented as {string.Join(" or ", types)}.");
            return;
        }

        if (json is JsonArray items && schema["items"] is JsonObject item)
        {
            for (int i = 0; i < items.Count; i++)
            {
                Compare(items[i], item, $"{at}[{i}]", failures);
            }
        }
        else if (json is JsonObject obj && schema["properties"] is JsonObject properties)
        {
            failures.AddRange(obj.Where(p => !properties.ContainsKey(p.Key)).Select(p => $"{at}.{p.Key}: sent, not documented."));
            failures.AddRange(properties.Where(p => !obj.ContainsKey(p.Key)).Select(p => $"{at}.{p.Key}: documented, not sent."));
            foreach ((string name, JsonNode? property) in properties.Where(p => obj.ContainsKey(p.Key)))
            {
                Compare(obj[name], property!.AsObject(), $"{at}.{name}", failures);
            }
        }
    }

    private JsonObject Resolve(JsonObject schema)
    {
        while ((string?)schema["$ref"] is { } reference)
        {
            JsonNode node = document;
            foreach (string part in reference.TrimStart('#', '/').Split('/'))
            {
                node = node[part] ?? throw new InvalidOperationException($"{reference} is not in the document.");
            }

            schema = node.AsObject();
        }

        return schema;
    }
}
