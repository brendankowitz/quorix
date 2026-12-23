// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Core.Pipeline;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>Answers a query as storage may: a selected property that an entity does not have comes back as null.</summary>
internal sealed class MissingAsNull(params string[] properties) : HttpPipelinePolicy
{
    public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) => throw new NotSupportedException();

    public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        await ProcessNextAsync(message, pipeline);
        if (message.Request.Method != RequestMethod.Get || !message.Request.Uri.ToString().Contains("$select", StringComparison.OrdinalIgnoreCase)
            || message.Response.ContentStream is not { } content)
        {
            return;
        }

        JsonNode body = (await JsonNode.ParseAsync(content, cancellationToken: message.CancellationToken))!;
        foreach (JsonObject entity in body["value"]!.AsArray().Select(e => e!.AsObject()))
        {
            foreach (string missing in properties.Where(p => !entity.ContainsKey(p)))
            {
                entity[missing] = null;
            }
        }

        message.Response.ContentStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body.ToJsonString()));
    }
}
