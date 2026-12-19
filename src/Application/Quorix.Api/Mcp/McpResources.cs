// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Quorix.Api.Guides;
using Quorix.Application.Configuration;

namespace Quorix.Api.Mcp;

/// <summary>
/// The resources: <c>qx://rules/current</c> (the rules text for the configured version, with the version and
/// the text's SHA-256 in <c>_meta</c>) and <c>qx://schema/{type}</c> (the JSON Schema of each write body, the
/// one its tool takes). Each answer carries a cache lifetime. The other resources the specification names
/// (consensus, scorecard, learning) are served by tools for now.
/// </summary>
internal static class McpResources
{
    public const string RulesUri = "qx://rules/current";

    public const string SchemaPrefix = "qx://schema/";

    /// <summary>The rules version follows configuration, so clients re-read it after five minutes.</summary>
    public static readonly TimeSpan RulesLifetime = TimeSpan.FromMinutes(5);

    public static ValueTask<ListResourcesResult> ListAsync(RequestContext<ListResourcesRequestParams> request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ListResourcesResult
        {
            Resources =
            [
                new Resource { Uri = RulesUri, Name = "rules", Title = "Platform rules", MimeType = "text/markdown", Description = "The current rules; acknowledge their version before writing." },
                .. McpCatalog.SchemaTypes.Keys.Select(type => new Resource
                {
                    Uri = SchemaPrefix + type,
                    Name = "schema-" + type,
                    Title = $"Schema: {type}",
                    MimeType = "application/schema+json",
                    Description = $"JSON Schema 2020-12 of the {type} write body.",
                }),
            ],
            TimeToLive = McpServerSetup.ListLifetime,
            CacheScope = CacheScope.Public,
        });

    public static ValueTask<ListResourceTemplatesResult> ListTemplatesAsync(RequestContext<ListResourceTemplatesRequestParams> request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ListResourceTemplatesResult
        {
            ResourceTemplates =
            [
                new ResourceTemplate
                {
                    UriTemplate = SchemaPrefix + "{type}",
                    Name = "schema",
                    Title = "Write schema",
                    MimeType = "application/schema+json",
                    Description = $"JSON Schema 2020-12 of a write body; type is one of {string.Join(", ", McpCatalog.SchemaTypes.Keys)}.",
                },
            ],
            TimeToLive = McpServerSetup.ListLifetime,
            CacheScope = CacheScope.Public,
        });

    public static ValueTask<ReadResourceResult> ReadAsync(RequestContext<ReadResourceRequestParams> request, CancellationToken cancellationToken)
    {
        IServiceProvider services = McpServerSetup.Http(request.Services).RequestServices;
        string? uri = request.Params?.Uri;
        if (uri == RulesUri)
        {
            string version = services.GetRequiredService<RulesOptions>().CurrentVersion;
            GuideDocument rules = AgentGuides.Rules(version);
            return ValueTask.FromResult(new ReadResourceResult
            {
                Contents =
                [
                    new TextResourceContents
                    {
                        Uri = RulesUri,
                        MimeType = "text/markdown",
                        Text = rules.Text,
                        Meta = new JsonObject { ["version"] = version, ["sha256"] = rules.Sha256 },
                    },
                ],
                TimeToLive = RulesLifetime,
                CacheScope = CacheScope.Public,
            });
        }

        if (uri is not null && uri.StartsWith(SchemaPrefix, StringComparison.Ordinal)
            && services.GetRequiredService<McpCatalog>().Schemas.TryGetValue(uri[SchemaPrefix.Length..], out string? schema))
        {
            return ValueTask.FromResult(new ReadResourceResult
            {
                Contents = [new TextResourceContents { Uri = uri, MimeType = "application/schema+json", Text = schema }],
                TimeToLive = McpServerSetup.ListLifetime,
                CacheScope = CacheScope.Public,
            });
        }

        throw new McpProtocolException("There is no resource with that URI; list them with resources/list.", McpErrorCode.ResourceNotFound);
    }
}
