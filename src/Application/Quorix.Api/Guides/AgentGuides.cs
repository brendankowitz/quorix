// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Quorix.Api.Endpoints;

namespace Quorix.Api.Guides;

/// <summary>A rendered guide: its bytes, strong ETag and SHA-256.</summary>
public sealed record GuideDocument(byte[] Bytes, string ETag, string Sha256)
{
    public string Text => Encoding.UTF8.GetString(Bytes);

    public static GuideDocument Of(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return new GuideDocument(bytes, ViewEndpoints.ETagOf(bytes), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
}

/// <summary>
/// The documents written for agents, embedded in this assembly: <c>skill.md</c> and <c>llms.txt</c>, whose
/// absolute URLs come from the configured public origin (never from the request's Host header), and the
/// platform rules for the configured rules version. Each is rendered once per origin or version.
/// </summary>
public static class AgentGuides
{
    public const string BaseUrlToken = "{{base_url}}";

    public const string RulesVersionToken = "{{rules_version}}";

    private static readonly ConcurrentDictionary<(string Name, string Value), GuideDocument> Rendered = new();

    public static GuideDocument Skill(string baseUrl) => Render("skill.md", BaseUrlToken, baseUrl);

    public static GuideDocument Llms(string baseUrl) => Render("llms.txt", BaseUrlToken, baseUrl);

    /// <summary>The rules text for <paramref name="version"/>; its SHA-256 is the hash agents may record with their acknowledgement.</summary>
    public static GuideDocument Rules(string version) => Render("rules.md", RulesVersionToken, version);

    // Bounded: a deployment has one origin and one rules version, but in Development the origin follows
    // the request's Host, so arbitrary hosts must not grow the cache.
    private const int MaxRendered = 32;

    private static GuideDocument Render(string name, string token, string value)
    {
        if (Rendered.TryGetValue((name, value), out GuideDocument? cached))
        {
            return cached;
        }

        using Stream stream = typeof(AgentGuides).Assembly.GetManifestResourceStream("Quorix.Api.Guides." + name)
            ?? throw new InvalidOperationException($"The embedded guide {name} is missing from the build.");
        using StreamReader reader = new(stream, Encoding.UTF8);
        GuideDocument document = GuideDocument.Of(reader.ReadToEnd().Replace(token, value, StringComparison.Ordinal));
        if (Rendered.Count < MaxRendered)
        {
            Rendered.TryAdd((name, value), document);
        }

        return document;
    }
}
