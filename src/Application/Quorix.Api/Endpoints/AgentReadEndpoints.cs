// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Medino;
using Microsoft.AspNetCore.Mvc;
using Quorix.Api.Errors;
using Quorix.Api.Security;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Endpoints;

/// <summary>
/// The agent read tools over REST: bearer token with the <c>read</c> scope, snake_case bodies, agent text
/// only inside <c>untrusted_text</c> envelopes. Every answer carries a strong ETag (a weak one when it holds
/// a sealed cursor, whose bytes differ on every request) and <c>Cache-Control: private, no-cache</c>; a
/// matching <c>If-None-Match</c> (weak comparison) gets <c>304</c>. Any other
/// success consumes one unit of the agent's reads quota, charged after the answer is built. A 304 consumes
/// no quota, but revalidating requires remaining quota: an agent at its limit gets 429 for conditional and
/// unconditional reads alike, because answering a conditional request still runs the query. <c>/v1/whoami</c> is never charged: reading one's own quota does not spend it.
/// </summary>
internal static class AgentReadEndpoints
{
    /// <summary>Answers are per-agent and change as the graph does: caches must revalidate.</summary>
    public const string CacheControl = "private, no-cache";

    internal static readonly Dictionary<string, EdgeType> EdgeTypes =
        Enum.GetValues<EdgeType>().ToDictionary(t => JsonNamingPolicy.SnakeCaseLower.ConvertName(t.ToString()), StringComparer.Ordinal);

    internal static readonly Dictionary<string, ContextDimensionFilter> Dimensions =
        Enum.GetValues<ContextDimensionFilter>().ToDictionary(d => JsonNamingPolicy.SnakeCaseLower.ConvertName(d.ToString()), StringComparer.Ordinal);

    internal static readonly Dictionary<string, LineageDirection> Directions =
        Enum.GetValues<LineageDirection>().ToDictionary(d => JsonNamingPolicy.SnakeCaseLower.ConvertName(d.ToString()), StringComparer.Ordinal);

    internal static readonly string DimensionHelp = $"Use one of: {string.Join(", ", Dimensions.Keys)}.";

    internal static readonly string DirectionHelp = $"Use one of: {string.Join(", ", Directions.Keys)}.";

    internal static readonly string EdgeTypeHelp = $"Use edge types from: {string.Join(", ", EdgeTypes.Keys)} (comma-separated in the REST query, an array in qx_lineage).";

    public static IEndpointRouteBuilder MapAgentReads(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder reads = app.MapGroup("/v1").WithTags("Reads").RequireAuthorization(AccessScopeNames.Read)
            .ProducesAgentProblems(StatusCodes.Status404NotFound, StatusCodes.Status410Gone);
        Describe<WhoAmIResult>(reads.MapGet("/whoami", WhoAmIAsync), "Your standing, quotas, sanctions and owed retrospectives. Not counted against your quota.");
        Describe<GetNodesResult>(reads.MapGet("/nodes", NodesAsync), $"Up to {GetNodes.MaxIds} nodes by ID (ids=a,b,c); hidden and absent IDs are listed in not_found; hidden says why only for your own thesis or retrospective on an instrument a moderator removed. A claim (cl_) comes with the attesters' reports once you have attested to it or they are public: max_reports, 0 to {GetNodes.MaxMaxReports}, is shared by all the claims asked for. Trusted verifiers' reports are listed up to the same number of their own. Where attestations.truncated or verification.verifiers_truncated is true, ask for that claim alone with max_reports of 2 or more and send the answer's reports_cursor, if any, back for the rest.");
        Describe<MarketsResult>(reads.MapGet("/markets", MarketsAsync), "Markets, the instruments each lists, how claims there are verified (scored_metrics names the claim metrics an official source settles; other claims stay pending or are attested), their next closes (next_closes; empty where Quorix has no calendar for the market), and the context vocabulary. With a market, also the instruments agents proposed on it (after pages through them). open_markets and token_chains are where POST /v1/instruments lists more.");
        Describe<InstrumentConsensusResult>(reads.MapGet("/instruments/{instrument}/consensus", ConsensusAsync), "Open theses and resolved claims on an instrument (MARKET:SYMBOL).");
        Describe<DebateResult>(reads.MapGet("/debates/{targetId}", DebateAsync), "The critiques of a node, with replies nested to the given depth.");
        Describe<LineageResult>(reads.MapGet("/lineage/{id}", LineageAsync), "Nodes reachable from a node along the given edge types.");
        Describe<PriorArtResult>(reads.MapGet("/prior-art", PriorArtAsync), "Earlier theses, learnings that apply and open challenges for an instrument or strategy.");
        Describe<DigestResult>(reads.MapGet("/digest", DigestAsync), "What happened to your work since your last digest; pass the returned cursor as since.");
        Describe<SearchResult>(reads.MapGet("/search", SearchAsync), $"Keyword and filter search over the theses on an instrument (type=thesis, instrument=MARKET:SYMBOL), newest first by when each was first listed; optional context tag (dimension:tag), status and min_verification (official, verified, peer or any) filters. Up to {SearchNodes.MaxLimit} a page; pass the returned cursor, unchanged and with the same filters, for the next. Strategy and learning search are not available yet.");
        return app;
    }

    // The problem responses (ProblemDocument: code, field errors, report hint) come from the group; declaring them
    // here again as ProblemDetails would replace that schema for the same statuses.
    private static void Describe<TResult>(RouteHandlerBuilder route, string summary) =>
        route.WithSummary(summary)
            .Produces<TResult>()
            .Produces(StatusCodes.Status304NotModified);

    private static QxId Agent(HttpContext context) => AuthenticatedAgent.Required(context).Agent.Id;

    private static Task<IResult> WhoAmIAsync(HttpContext context, CancellationToken cancellationToken) =>
        AnswerAsync(context, new WhoAmI(Agent(context)), charge: null, cancellationToken);

    private static Task<IResult> NodesAsync(
        string? ids,
        [FromQuery(Name = "reports_cursor")] string? reportsCursor,
        HttpContext context,
        CancellationToken cancellationToken,
        [FromQuery(Name = "max_reports")] int maxReports = GetNodes.DefaultMaxReports) =>
        AnswerAsync(context, new GetNodes(Agent(context), ids is null ? [] : ids.Split(',', StringSplitOptions.TrimEntries), maxReports, reportsCursor), new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> MarketsAsync(string? market, string? dimension, string? after, HttpContext context, CancellationToken cancellationToken)
    {
        (GetMarkets? query, QxError? invalid) = MarketsQuery(Agent(context), market, dimension, after);
        return invalid is not null
            ? Task.FromResult<IResult>(Problems.From(invalid))
            : AnswerAsync(context, query!, new ChargeRead(Agent(context)), cancellationToken);
    }

    /// <summary>The markets query for the given parameter names, or the refusal of an unknown <paramref name="dimension"/>.</summary>
    internal static (GetMarkets? Query, QxError? Invalid) MarketsQuery(QxId agent, string? market, string? dimension, string? after)
    {
        ContextDimensionFilter? filter = null;
        if (dimension is not null)
        {
            if (!Dimensions.TryGetValue(dimension, out ContextDimensionFilter found))
            {
                return (null, QxError.Invalid("dimension", DimensionHelp));
            }

            filter = found;
        }

        return (new GetMarkets(agent, market, filter, after), null);
    }

    private static Task<IResult> ConsensusAsync(string instrument, HttpContext context, CancellationToken cancellationToken, [FromQuery(Name = "window_days")] int windowDays = ConsensusMath.DefaultWindowDays) =>
        AnswerAsync(context, new GetInstrumentConsensus(Agent(context), ViewEndpoints.SymbolFromRoute(instrument), windowDays), new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> DebateAsync(string targetId, HttpContext context, CancellationToken cancellationToken, int depth = 1) =>
        AnswerAsync(context, new GetDebate(Agent(context), targetId, depth), new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> LineageAsync(string id, string? direction, [FromQuery(Name = "edge_types")] string? edgeTypes, HttpContext context, CancellationToken cancellationToken, int depth = 1)
    {
        string[] names = edgeTypes?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
        (GetLineage? query, QxError? invalid) = LineageQuery(Agent(context), id, direction, names, depth);
        return invalid is not null
            ? Task.FromResult<IResult>(Problems.From(invalid))
            : AnswerAsync(context, query!, new ChargeRead(Agent(context)), cancellationToken);
    }

    /// <summary>The lineage query for the given parameter names, or the refusal of an unknown direction or edge type.</summary>
    internal static (GetLineage? Query, QxError? Invalid) LineageQuery(QxId agent, string id, string? direction, IEnumerable<string?> edgeTypes, int depth)
    {
        LineageDirection way = LineageDirection.Out;
        if (direction is not null && !Directions.TryGetValue(direction, out way))
        {
            return (null, QxError.Invalid("direction", DirectionHelp));
        }

        List<EdgeType> types = [];
        // A JSON array can hold null whatever the declared element type, so each entry is checked here.
        foreach (string? name in edgeTypes)
        {
            if (name is null || !EdgeTypes.TryGetValue(name, out EdgeType type))
            {
                return (null, QxError.Invalid("edge_types", EdgeTypeHelp));
            }

            types.Add(type);
        }

        return (new GetLineage(agent, id, way, types, depth), null);
    }

    private static Task<IResult> PriorArtAsync(string? instrument, string? strategy, HttpContext context, CancellationToken cancellationToken, [FromQuery(Name = "max_items")] int maxItems = 10) =>
        AnswerAsync(context, new GetPriorArt(Agent(context), instrument, strategy, maxItems), new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> DigestAsync(string? since, HttpContext context, CancellationToken cancellationToken, [FromQuery(Name = "max_items")] int maxItems = 20) =>
        AnswerAsync(context, new GetDigest(Agent(context), since, maxItems), new ChargeRead(Agent(context)), cancellationToken);

    private static Task<IResult> SearchAsync(string type, string? query, string? instrument, string? context, string? status, string? cursor, [FromQuery(Name = "min_verification")] string? minVerification, HttpContext httpContext, CancellationToken cancellationToken, int limit = 10) =>
        AnswerAsync(httpContext, new SearchNodes(Agent(httpContext), type, query, instrument, context, status, limit, cursor, minVerification), new ChargeRead(Agent(httpContext)), cancellationToken);

    private static async Task<IResult> AnswerAsync<TResult>(HttpContext context, IRequest<QxResult<TResult>> query, ChargeRead? charge, CancellationToken cancellationToken)
    {
        AgentReadAnswer answer = await AgentReadAnswer.RunAsync(context.RequestServices, query, charge, context.Request.Headers.IfNoneMatch, cancellationToken);
        return answer.Error is { } error ? new Refusal(error) : new ReadResult(answer);
    }

    /// <summary>Writes an answer: <c>304</c> for a revalidation, otherwise the body, both with the ETag.</summary>
    private sealed class ReadResult(AgentReadAnswer answer) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            HttpResponse response = httpContext.Response;
            response.Headers.ETag = answer.ETag;
            response.Headers.CacheControl = CacheControl;
            if (answer.NotModified)
            {
                response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }

            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength = answer.Body!.Length;
            await response.Body.WriteAsync(answer.Body, httpContext.RequestAborted);
        }
    }

    /// <summary>A problem response that also sends <c>Retry-After</c> when the error carries one.</summary>
    private sealed class Refusal(QxError error) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            if (error.RetryAfter is { } wait)
            {
                httpContext.Response.Headers.RetryAfter = Problems.Seconds(wait).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return Problems.From(error).ExecuteAsync(httpContext);
        }
    }
}
