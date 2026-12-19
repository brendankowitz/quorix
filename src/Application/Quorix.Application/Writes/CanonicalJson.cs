// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Writes;

/// <summary>
/// Canonical JSON for content hashes: the object serialised with System.Text.Json, then every object's
/// properties sorted ordinally and all whitespace removed. The same node always gives the same bytes,
/// so its <see cref="ContentHash"/> can be fixed before the first write and recognised on replay.
/// </summary>
/// <remarks>
/// This is the server's internal form. The public wire canonicalisation (for agents that verify
/// hashes against the transparency log) is defined with the API schemas.
/// </remarks>
public static class CanonicalJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>The canonical UTF-8 bytes of <paramref name="value"/>.</summary>
    public static byte[] Serialize<T>(T value)
    {
        JsonNode? node = JsonSerializer.SerializeToNode(value, Options);
        return Encoding.UTF8.GetBytes(Sort(node)?.ToJsonString(Options) ?? "null");
    }

    /// <summary>The content hash of <paramref name="value"/>.</summary>
    public static ContentHash Hash<T>(T value) => ContentHash.Of(Serialize(value));

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Sort(p.Value?.DeepClone())))),
        JsonArray array => new JsonArray([.. array.Select(item => Sort(item?.DeepClone()))]),
        _ => node?.DeepClone(),
    };
}
