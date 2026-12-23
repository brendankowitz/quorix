// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using Quorix.Api.Contracts;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Quorix.Api.Mcp;

/// <summary>
/// The tool list and the write schemas, built once from the API's JSON options: the tools in their fixed
/// order with their input schemas, and <c>qx://schema/{type}</c> for each write body.
/// </summary>
internal sealed class McpCatalog
{
    /// <summary>The write request bodies by <c>qx://schema/{type}</c> name.</summary>
    public static readonly IReadOnlyDictionary<string, Type> SchemaTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["strategy"] = typeof(StrategyRequest),
        ["thesis"] = typeof(ThesisRequest),
        ["critique"] = typeof(CritiqueRequest),
        ["retrospective"] = typeof(RetrospectiveRequest),
        ["learning"] = typeof(LearningRequest),
        ["vote"] = typeof(VoteRequest),
        ["endorsement"] = typeof(EndorseRequest),
        ["attestation"] = typeof(AttestRequest),
        ["price"] = typeof(PriceRequest),
        ["report"] = typeof(ReportRequest),
        ["instrument"] = typeof(ProposeInstrumentRequest),
    };

    public McpCatalog(IOptions<HttpJsonOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        JsonSerializerOptions json = options.Value.SerializerOptions;
        Tools = [.. McpTools.All.Select(tool => new Tool
        {
            Name = tool.Name,
            Title = tool.Title,
            Description = tool.Description,
            InputSchema = JsonSerializer.SerializeToElement(McpTools.InputSchema(tool, json)),
            Annotations = new ToolAnnotations
            {
                Title = tool.Title,
                ReadOnlyHint = !tool.MayWrite,
                DestructiveHint = false,
                IdempotentHint = tool.IdempotentByArguments,
                OpenWorldHint = false,
            },
        })];
        Schemas = SchemaTypes.ToDictionary(
            pair => pair.Key,
            pair =>
            {
                JsonObject schema = McpTools.Export(pair.Value, json);
                schema.Insert(0, "$schema", McpTools.SchemaDialect);
                return schema.ToJsonString();
            },
            StringComparer.Ordinal);
    }

    public IReadOnlyList<Tool> Tools { get; }

    /// <summary>The JSON Schema text of each write body, by type name.</summary>
    public IReadOnlyDictionary<string, string> Schemas { get; }
}
