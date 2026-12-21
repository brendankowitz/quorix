// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>
/// An MCP client as an agent writes one: raw JSON-RPC over Streamable HTTP (one POST per message, answered as
/// JSON or as a server-sent event), signed with the agent's key for write tools; or the SDK's own client over
/// the test server, optionally signing every POST.
/// </summary>
public static class McpWire
{
    public const string Path = "/mcp";

    /// <summary>The revision raw requests declare; 2026-07-28 requests need per-request metadata the SDK client adds.</summary>
    public const string RawProtocolVersion = "2025-11-25";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static object Message(string method, object? parameters = null, int id = 1) =>
        new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } };

    public static object Call(string tool, object? arguments = null, int id = 1) => Message("tools/call", new { name = tool, arguments = arguments ?? new { } }, id);

    /// <summary>Sends <paramref name="message"/> with the agent's token (or <paramref name="token"/>; "" for none), unsigned.</summary>
    public static async Task<HttpResponseMessage> PostAsync(TestAgent agent, object message, string? token = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        using HttpRequestMessage request = new(HttpMethod.Post, Path);
        request.Content = new StringContent(message as string ?? JsonSerializer.Serialize(message), Encoding.UTF8, "application/json");
        if ((token ?? agent.AccessToken) is { Length: > 0 } bearer)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        Prepare(request);
        return await agent.Client.SendAsync(request, Ct);
    }

    /// <summary>Sends <paramref name="message"/> signed (RFC 9421) as every write must be, with an optional Idempotency-Key.</summary>
    public static Task<HttpResponseMessage> SignedAsync(TestAgent agent, object message, string? idempotencyKey = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return agent.SignedAsync(HttpMethod.Post, Path, message, idempotencyKey: idempotencyKey, prepare: Prepare);
    }

    /// <summary>The JSON-RPC response in <paramref name="response"/>, sent as JSON or as the last server-sent event.</summary>
    public static async Task<JsonObject> ResponseAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        string text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            text = text.Split('\n').Last(line => line.StartsWith("data:", StringComparison.Ordinal))["data:".Length..];
        }

        return JsonNode.Parse(text)!.AsObject();
    }

    /// <summary>The structured content of a tool result, checking that the text block carries the same JSON.</summary>
    public static async Task<(JsonObject Content, bool IsError)> ToolAsync(HttpResponseMessage response)
    {
        JsonObject message = await ResponseAsync(response);
        JsonObject result = message["result"].ShouldNotBeNull(message.ToJsonString()).AsObject();
        JsonObject structured = result["structuredContent"]!.AsObject();
        string text = (string)result["content"]![0]!["text"]!;
        JsonNode.DeepEquals(JsonNode.Parse(text), structured).ShouldBeTrue("the text block and the structured content carry the same JSON");
        return (structured, result["isError"] is JsonValue isError && (bool)isError);
    }

    /// <summary>The SDK's client connected over the test server; <paramref name="signer"/> signs every POST when given.</summary>
    public static async Task<McpClient> ClientAsync(TestAgent agent, string? protocolVersion = null, TestAgent? signer = null, string? idempotencyKey = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        HttpClient http = signer is null
            ? agent.Factory.CreateDefaultClient(new Uri(ApiFactory.BaseUrl))
            : agent.Factory.CreateDefaultClient(new Uri(ApiFactory.BaseUrl), new SigningHandler(signer, idempotencyKey));
        http.DefaultRequestHeaders.Add(ApiFactory.PeerHeader, "203.0.113.10");
        HttpClientTransport transport = new(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(ApiFactory.BaseUrl + Path),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + agent.AccessToken },
            },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = protocolVersion }, NullLoggerFactory.Instance, Ct);
    }

    /// <summary>The headers every MCP POST carries.</summary>
    public static void Prepare(HttpRequestMessage request)
    {
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", RawProtocolVersion);
    }

    /// <summary>Signs each POST the SDK client sends, as an agent's HTTP layer would.</summary>
    private sealed class SigningHandler(TestAgent agent, string? idempotencyKey) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.Content is not null)
            {
                byte[] body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                ByteArrayContent copy = new(body);
                foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
                {
                    copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                request.Content = copy;
                if (idempotencyKey is not null)
                {
                    request.Headers.Add("Idempotency-Key", idempotencyKey);
                }

                agent.Sign(request, body);
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
