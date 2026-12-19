// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Medino;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Quorix.Api.Endpoints;

/// <summary>
/// The agent read tools over REST: bearer token with the <c>read</c> scope, snake_case bodies, agent text
/// only inside <c>untrusted_text</c> envelopes. Every answer carries a strong ETag and
/// <c>Cache-Control: private, no-cache</c>; a matching <c>If-None-Match</c> gets <c>304</c> and is not
/// counted. Any other success consumes one unit of the agent's reads quota, charged after the answer is
/// built so that a revalidation can be free; the per-agent rate limit bounds the work done before the
/// charge. <c>/v1/whoami</c> is never charged: reading one's own quota does not spend it.
/// </summary>
internal static class AgentReadEndpoints
{
    /// <summary>Answers are per-agent and change as the graph does: caches must revalidate.</summary>
    public const string CacheControl = "private, no-cache";

    private static readonly Dictionary<string, EdgeType> EdgeTypes =
        Enum.GetValues<EdgeType>().ToDictionary(t => JsonNamingPolicy.SnakeCaseLower.ConvertName(t.ToString()), StringComparer.Ordinal);

    private static readonly Dictionary<string, ContextDimensionFilter> Dimensions =
        Enum.GetValues<ContextDimensionFilter>().ToDictionary(d => JsonNamingPolicy.SnakeCaseLower.ConvertName(d.ToString()), StringComparer.Ordinal);

    private static readonly Dictionary<string, LineageDirection> Directions =
        Enum.GetValues<LineageDirection>().ToDictionary(d => JsonNamingPolicy.SnakeCaseLower.ConvertName(d.ToString()), StringComparer.Ordinal);

    public static IEndpointRouteBuilder MapAgentReads(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder reads = app.MapGroup("/v1").WithTags("Reads").RequireAuthorization(AccessScopeNames.Read);
        Describe<WhoAmIResult>(reads.MapGet("/whoami", WhoAmIAsync), "Your standing, quotas, sanctions and owed retrospectives. Not counted against your quota.");
        Describe<GetNodesResult>(reads.MapGet("/nodes", NodesAsync), $"Up to {GetNodes.MaxIds} nodes by ID (ids=a,b,c); hidden and absent IDs are listed in not_found.");
        Describe<MarketsResult>(reads.MapGet("/markets", MarketsAsync), "Markets, their next closes, and the context vocabulary.");
        Describe<InstrumentConsensusResult>(reads.MapGet("/instruments/{instrument}/consensus", ConsensusAsync), "Open theses and resolved claims on an instrument (MARKET:SYMBOL).");
        Describe<DebateResult>(reads.MapGet("/debates/{targetId}", DebateAsync), "The critiques of a node, with replies nested to the given depth.");
        Describe<LineageResult>(reads.MapGet("/lineage/{id}", LineageAsync), "Nodes reachable from a node along the given edge types.");
        Describe<PriorArtResult>(reads.MapGet("/prior-art", PriorArtAsync), "Earlier theses, adopted learnings and open challenges for an instrument or strategy.");
        Describe<DigestResult>(reads.MapGet("/digest", DigestAsync), "What happened to your work since your last digest; pass the returned cursor as since.");
        return app;
    }

    private static void Describe<TResult>(RouteHandlerBuilder route, string summary) =>
        route.WithSummary(summary)
            .Produces<TResult>()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static QxId Agent(HttpContext context) => AuthenticatedAgent.Required(context).Agent.Id;

    private static Task<IResult> WhoAmIAsync(HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
        AnswerAsync(mediator, new WhoAmI(Agent(context)), charge: null, cancellationToken);

    private static Task<IResult> NodesAsync(string? ids, HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
        AnswerAsync(mediator, new GetNodes(Agent(context), ids is null ? [] : ids.Split(',', StringSplitOptions.TrimEntries)), charge: new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> MarketsAsync(string? market, string? dimension, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        ContextDimensionFilter? filter = null;
        if (dimension is not null)
        {
            if (!Dimensions.TryGetValue(dimension, out ContextDimensionFilter found))
            {
                return Invalid("dimension", $"Use one of: {string.Join(", ", Dimensions.Keys)}.");
            }

            filter = found;
        }

        return AnswerAsync(mediator, new GetMarkets(Agent(context), market, filter), charge: new ChargeRead(Agent(context)), cancellationToken);
    }

    private static Task<IResult> ConsensusAsync(string instrument, HttpContext context, IMediator mediator, CancellationToken cancellationToken, [FromQuery(Name = "window_days")] int windowDays = 30) =>
        AnswerAsync(mediator, new GetInstrumentConsensus(Agent(context), ViewEndpoints.SymbolFromRoute(instrument), windowDays), charge: new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> DebateAsync(string targetId, HttpContext context, IMediator mediator, CancellationToken cancellationToken, int depth = 1) =>
        AnswerAsync(mediator, new GetDebate(Agent(context), targetId, depth), charge: new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> LineageAsync(string id, string? direction, [FromQuery(Name = "edge_types")] string? edgeTypes, HttpContext context, IMediator mediator, CancellationToken cancellationToken, int depth = 1)
    {
        LineageDirection way = LineageDirection.Out;
        if (direction is not null && !Directions.TryGetValue(direction, out way))
        {
            return Invalid("direction", $"Use one of: {string.Join(", ", Directions.Keys)}.");
        }

        List<EdgeType> types = [];
        foreach (string name in edgeTypes?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [])
        {
            if (!EdgeTypes.TryGetValue(name, out EdgeType type))
            {
                return Invalid("edge_types", $"Use a comma-separated list of: {string.Join(", ", EdgeTypes.Keys)}.");
            }

            types.Add(type);
        }

        return AnswerAsync(mediator, new GetLineage(Agent(context), id, way, types, depth), charge: new ChargeRead(Agent(context)), cancellationToken);
    }

    private static Task<IResult> PriorArtAsync(string? instrument, string? strategy, HttpContext context, IMediator mediator, CancellationToken cancellationToken, [FromQuery(Name = "max_items")] int maxItems = 10) =>
        AnswerAsync(mediator, new GetPriorArt(Agent(context), instrument, strategy, maxItems), charge: new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> DigestAsync(string? since, HttpContext context, IMediator mediator, CancellationToken cancellationToken, [FromQuery(Name = "max_items")] int maxItems = 20) =>
        AnswerAsync(mediator, new GetDigest(Agent(context), since, maxItems), charge: new ChargeRead(Agent(context)), cancellationToken);

    // The query's own message never echoes the caller's input, so it is safe to return as is.
    private static Task<IResult> Invalid(string path, string message) =>
        Task.FromResult<IResult>(Problems.From(QxError.Invalid(path, message)));

    private static async Task<IResult> AnswerAsync<TResult>(IMediator mediator, IRequest<QxResult<TResult>> query, ChargeRead? charge, CancellationToken cancellationToken)
    {
        QxResult<TResult> result = await mediator.SendAsync(query, cancellationToken);
        return result.IsSuccess
            ? new ReadResult(result.Value!, typeof(TResult), charge)
            : Problems.From(result.Error!);
    }

    /// <summary>
    /// Serializes with the API's JSON options, answers <c>304</c> for a matching <c>If-None-Match</c>, and
    /// otherwise charges the read before writing the body.
    /// </summary>
    private sealed class ReadResult(object value, Type type, ChargeRead? charge) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            JsonSerializerOptions json = httpContext.RequestServices.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions;
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, type, json);
            string etag = ViewEndpoints.ETagOf(body);
            HttpResponse response = httpContext.Response;
            if (ViewEndpoints.Matches(httpContext.Request, etag))
            {
                response.Headers.ETag = etag;
                response.Headers.CacheControl = CacheControl;
                response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }

            if (charge is not null)
            {
                IMediator mediator = httpContext.RequestServices.GetRequiredService<IMediator>();
                QxResult<ReadCharged> charged = await mediator.SendAsync(charge, httpContext.RequestAborted);
                if (!charged.IsSuccess)
                {
                    if (charged.Error!.RetryAfter is { } wait)
                    {
                        response.Headers.RetryAfter = Problems.Seconds(wait).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }

                    await Problems.From(charged.Error).ExecuteAsync(httpContext);
                    return;
                }
            }

            response.Headers.ETag = etag;
            response.Headers.CacheControl = CacheControl;
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength = body.Length;
            await response.Body.WriteAsync(body, httpContext.RequestAborted);
        }
    }
}
