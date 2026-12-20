// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// Stand-ins in planned bodies for node IDs that only exist once an earlier write of the same run returns. They
/// are read only in the slots that hold a node reference (<c>strategy.id</c>, <c>thesis.id</c> and
/// <c>derived_from[]</c>), so journal prose that happens to look like one is never replaced.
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

    /// <summary>
    /// True for a node-ID slot of a request body (<c>strategy.id</c>, <c>thesis.id</c>, <c>derived_from[i]</c>):
    /// the only places a reference is resolved, and IDs the server does not scan as text.
    /// </summary>
    public static bool IsSlot(string path) =>
        path is "strategy.id" or "thesis.id" || (path.StartsWith("derived_from[", StringComparison.Ordinal) && path.EndsWith(']'));

    /// <summary>The item keys <paramref name="body"/> refers to in its node-reference slots.</summary>
    public static IReadOnlyList<string> Keys(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return [.. Slots(body).Select(s => s.Key)];
    }

    /// <summary>A copy of <paramref name="body"/> with each node-reference slot's reference replaced by the node <paramref name="resolve"/> returns.</summary>
    public static JsonObject Resolve(JsonObject body, Func<string, string> resolve)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(resolve);
        JsonObject copy = body.DeepClone().AsObject();
        foreach ((string key, Action<string> set) in Slots(copy).ToList())
        {
            set(resolve(key));
        }

        return copy;
    }

    private static IEnumerable<(string Key, Action<string> Set)> Slots(JsonObject body)
    {
        foreach (string name in (string[])["strategy", "thesis"])
        {
            if (body[name] is JsonObject version && Reference(version["id"]) is { } key)
            {
                yield return (key, node => version["id"] = node);
            }
        }

        if (body["derived_from"] is JsonArray derived)
        {
            for (int i = 0; i < derived.Count; i++)
            {
                int at = i;
                if (Reference(derived[i]) is { } key)
                {
                    yield return (key, node => derived[at] = node);
                }
            }
        }
    }

    private static string? Reference(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) && TryParse(text, out string? key) ? key : null;
}
