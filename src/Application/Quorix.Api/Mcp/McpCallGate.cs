// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Api.Errors;
using Quorix.Api.Security;

namespace Quorix.Api.Mcp;

/// <summary>A <c>tools/call</c> the gate read and admitted: the tool and its arguments as sent.</summary>
internal sealed record McpGatedCall(McpToolSpec Tool, string ArgumentsJson);

/// <summary>
/// Reads the JSON-RPC message of an authenticated <c>POST /mcp</c> before the MCP server does, so the HTTP
/// controls of the REST mirror apply per tool: a <c>tools/call</c> whose token lacks the tool's scope is
/// refused with 403 <c>insufficient_scope</c>, and a call to a write tool is marked so that
/// <see cref="RequestSignatureMiddleware"/> requires an RFC 9421 signature over the request, exactly as on a
/// REST write. The tool handler runs the tool the gate admitted, with the arguments the gate read, and refuses
/// a call whose tool name the server parsed differently, so the two parsers cannot disagree about what runs.
/// One message per request, as a JSON object without repeated members: a batch or a repeated member is
/// refused with 400 before anything runs.
/// </summary>
public sealed class McpCallGate(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!HttpMethods.IsPost(context.Request.Method)
            || context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is null
            || context.Features.Get<AuthenticatedAgent>() is null)
        {
            await next(context);
            return;
        }

        BufferedBody? body = await BufferedBody.ReadAsync(context);
        if (body is null)
        {
            return;
        }

        McpGatedCall? call;
        try
        {
            call = Read(body.Bytes, out bool single);
            if (!single)
            {
                await Problems.WriteAsync(context, Quorix.Application.Results.QxErrorCodes.Invalid, "Send one JSON-RPC message per request, as a JSON object; batches are not accepted.");
                return;
            }
        }
        catch (JsonException)
        {
            await Problems.WriteAsync(context, Quorix.Application.Results.QxErrorCodes.Invalid, "Send one JSON-RPC message as valid JSON, with no member repeated.");
            return;
        }

        if (call is not null)
        {
            IReadOnlyList<string> scopes = call.Tool.Scopes;
            if (scopes.Count > 0 && !scopes.Any(scope => context.User.HasClaim(AgentTokenHandler.ScopeClaim, scope)))
            {
                // Requesting every listed scope satisfies an any-of requirement, so the challenge names them all.
                context.Response.Headers.WWWAuthenticate = $"Bearer error=\"insufficient_scope\", scope=\"{string.Join(' ', scopes)}\"";
                await Problems.WriteAsync(context, Problems.Codes.InsufficientScope, $"This tool needs the {string.Join(" or ", scopes)} scope; request it at /v1/oauth/token.");
                return;
            }

            context.Features.Set(call);
        }

        await next(context);
    }

    /// <summary>The admitted call when the message is a <c>tools/call</c> of a known tool; null for any other message.</summary>
    private static McpGatedCall? Read(byte[] body, out bool single)
    {
        using JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { AllowDuplicateProperties = false });
        JsonElement message = document.RootElement;
        single = message.ValueKind == JsonValueKind.Object;
        if (!single
            || !message.TryGetProperty("method", out JsonElement method)
            || method.ValueKind != JsonValueKind.String
            || method.GetString() != "tools/call"
            || !message.TryGetProperty("params", out JsonElement parameters)
            || parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("name", out JsonElement name)
            || name.ValueKind != JsonValueKind.String
            || McpTools.Find(name.GetString()) is not { } tool)
        {
            return null;
        }

        if (!parameters.TryGetProperty("arguments", out JsonElement arguments))
        {
            return new McpGatedCall(tool, "{}");
        }

        // Any action makes it the write, whose arguments then bind strictly, so an unknown action is refused there.
        bool acts = tool.Action is not null && arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("action", out _);
        return new McpGatedCall(acts ? tool.Action! : tool, arguments.GetRawText());
    }
}

/// <summary>Marks the MCP endpoint for <see cref="McpCallGate"/> and the authentication challenge.</summary>
public sealed class McpEndpointMetadata
{
    public const string Path = "/mcp";
}
