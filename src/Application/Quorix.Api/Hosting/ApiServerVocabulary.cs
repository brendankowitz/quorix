// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Microsoft.AspNetCore.Routing.Patterns;
using Quorix.Api.Errors;
using Quorix.Api.Mcp;
using Quorix.Application.Infrastructure.Pipeline;

namespace Quorix.Api.Hosting;

/// <summary>
/// The server's own names, read from what it actually serves: the MCP tool list (<see cref="McpTools.All"/>, matched
/// exactly, as <see cref="McpTools.Find"/> does), the route templates of every mapped endpoint (matched ignoring case,
/// as routing does), alone or after one of its methods (<c>POST /v1/theses</c>,
/// <c>GET /v1/theses/{id}</c>; parameter constraints and defaults dropped, as the API documents them), and the
/// error codes of <c>QxErrorCodes</c>, <see cref="Problems.Codes"/> and the OAuth token endpoint. Routes are read
/// once, on first use, when every endpoint is mapped.
/// </summary>
internal sealed class ApiServerVocabulary(EndpointDataSource endpoints) : IServerVocabulary
{
    /// <summary>OAuth 2.0 token errors (RFC 6749 section 5.2, and RFC 8707's invalid_target).</summary>
    private static readonly string[] OAuthErrors =
        ["invalid_request", "invalid_client", "invalid_grant", "unauthorized_client", "unsupported_grant_type", "invalid_scope", "invalid_target"];

    private readonly Lazy<FixedServerVocabulary> _vocabulary = new(() => Build(endpoints), LazyThreadSafetyMode.ExecutionAndPublication);

    public bool IsTool(string value) => _vocabulary.Value.IsTool(value);

    public bool IsErrorCode(string value) => _vocabulary.Value.IsErrorCode(value);

    private static FixedServerVocabulary Build(EndpointDataSource endpoints)
    {
        List<string> routes = [];
        foreach (RouteEndpoint endpoint in endpoints.Endpoints.OfType<RouteEndpoint>())
        {
            string template = Template(endpoint.RoutePattern);
            routes.Add(template);
            foreach (string method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            {
                routes.Add(method + " " + template);
            }
        }

        string[] codes = [.. FixedServerVocabulary.ApplicationErrorCodes, .. FixedServerVocabulary.ConstantsOf(typeof(Problems.Codes)), .. OAuthErrors];
        return new FixedServerVocabulary(McpTools.All.Select(t => t.Name), routes, codes);
    }

    /// <summary>The route as documented: a leading slash, parameters as <c>{name}</c> without constraints.</summary>
    internal static string Template(RoutePattern pattern)
    {
        StringBuilder text = new();
        foreach (RoutePatternPathSegment segment in pattern.PathSegments)
        {
            text.Append('/');
            foreach (RoutePatternPart part in segment.Parts)
            {
                text.Append(part switch
                {
                    RoutePatternLiteralPart literal => literal.Content,
                    RoutePatternParameterPart parameter => "{" + parameter.Name + "}",
                    RoutePatternSeparatorPart separator => separator.Content,
                    _ => string.Empty,
                });
            }
        }

        return text.Length == 0 ? "/" : text.ToString();
    }
}
