// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// Stand-ins in planned bodies for node IDs that only exist once an earlier write of the same run returns. They
/// are whole string values, so a journal string can never be mistaken for one unless it is exactly the token.
/// </summary>
public static class References
{
    private const string Prefix = "{{node:";
    private const string Suffix = "}}";

    public static string Node(string key) => Prefix + key + Suffix;

    public static bool TryParse(string value, [NotNullWhen(true)] out string? key)
    {
        ArgumentNullException.ThrowIfNull(value);
        key = value.StartsWith(Prefix, StringComparison.Ordinal) && value.EndsWith(Suffix, StringComparison.Ordinal)
            ? value[Prefix.Length..^Suffix.Length]
            : null;
        return key is not null;
    }

    /// <summary>A copy of <paramref name="body"/> with every reference replaced by the node <paramref name="resolve"/> returns for its key.</summary>
    public static JsonObject Resolve(JsonObject body, Func<string, string> resolve)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(resolve);
        JsonObject copy = body.DeepClone().AsObject();
        Replace(copy, resolve);
        return copy;
    }

    private static void Replace(JsonNode node, Func<string, string> resolve)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (string name in obj.Select(p => p.Key).ToList())
                {
                    if (obj[name] is { } child && Swapped(child, resolve) is { } replacement)
                    {
                        obj[name] = replacement;
                    }
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] is { } child && Swapped(child, resolve) is { } replacement)
                    {
                        array[i] = replacement;
                    }
                }

                break;
        }
    }

    // The resolved value for a reference token; otherwise null, after resolving inside the node in place
    // (a node cannot be reassigned to the parent it already has).
    private static JsonValue? Swapped(JsonNode node, Func<string, string> resolve)
    {
        if (node is JsonValue value && value.TryGetValue(out string? text) && TryParse(text, out string? key))
        {
            return JsonValue.Create(resolve(key));
        }

        Replace(node, resolve);
        return null;
    }
}
