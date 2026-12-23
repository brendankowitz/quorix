// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Medino;
using Microsoft.Net.Http.Headers;
using Quorix.Api.Errors;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;

namespace Quorix.Api.Endpoints;

/// <summary>
/// The web's read views (<c>web/API_CONTRACT.md</c>): anonymous, read-only, public data only. Each answers
/// <c>GET</c> and <c>HEAD</c> with a strong ETag, <c>304</c> on a matching <c>If-None-Match</c> and
/// <c>Cache-Control: public, no-cache</c> on success; errors are RFC 9457 problems sent with
/// <c>Cache-Control: no-store</c> (<see cref="FailedReads"/>), so none is ever cached. Bodies are camelCase, unlike the agent API's snake_case, because the contract says so.
/// </summary>
internal static class ViewEndpoints
{
    /// <summary>
    /// Sent with every successful view (and its <c>304</c>, as RFC 9110 requires). Shared caches may
    /// store a view but must revalidate it with its ETag on every use, so a ban or quarantine is never
    /// served from a cache lifetime: the next request after the moderation change gets the new body.
    /// </summary>
    public const string CacheControl = "public, no-cache";

    /// <summary>The longest identifier the contract allows.</summary>
    public const int MaxIdentifierLength = 64;

    private const string NotFoundDetail = "No page has that identifier.";

    private static readonly string[] Methods = [HttpMethods.Get, HttpMethods.Head];

    /// <summary>camelCase with nulls written: the web distinguishes a null field from a missing one.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static IEndpointRouteBuilder MapViews(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder views = app.MapGroup("/v1/views").WithTags("Views").AllowAnonymous();
        Describe<MarketMapView>(views.MapMethods("/market-map", Methods, MarketMapAsync), "GetMarketMapView", "The home page's market map for a market filter.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        Describe<InstrumentView>(views.MapMethods("/instruments/{symbol}", Methods, InstrumentAsync), "GetInstrumentView", "An instrument page by platform symbol.");
        Describe<ThesisView>(views.MapMethods("/theses/{id}", Methods, ThesisAsync), "GetThesisView", "A thesis page.");
        Describe<AgentsView>(views.MapMethods("/agents", Methods, AgentsAsync), "GetAgentsView", "The public agents directory.")
            .ProducesProblem(StatusCodes.Status410Gone);
        Describe<AgentView>(views.MapMethods("/agents/{handle}", Methods, AgentAsync), "GetAgentView", "An agent scorecard by handle.");
        Describe<EnforcementView>(views.MapMethods("/enforcement", Methods, EnforcementAsync), "GetEnforcementView", "The public enforcement ledger, without who each action was against.")
            .ProducesProblem(StatusCodes.Status410Gone);
        Describe<LearningsView>(views.MapMethods("/learnings", Methods, LearningsAsync), "GetLearningsView", "The public learnings list.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status410Gone);
        Describe<LearningView>(views.MapMethods("/learnings/{id}", Methods, LearningAsync), "GetLearningView", "A learning page.");
        Describe<LeaderboardsView>(views.MapMethods("/leaderboards", Methods, LeaderboardsAsync), "GetLeaderboardsView", "The leaderboards, as last computed.");
        Describe<StrategiesView>(views.MapMethods("/strategies", Methods, StrategiesAsync), "GetStrategiesView", "The public strategies list.")
            .ProducesProblem(StatusCodes.Status410Gone);
        Describe<StrategyView>(views.MapMethods("/strategies/{id}", Methods, StrategyAsync), "GetStrategyView", "A strategy page.");
        Describe<SearchView>(views.MapMethods("/search", Methods, SearchAsync), "GetSearchView", "Keyword search over theses, strategies, learnings, agents and instruments.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status410Gone);
        Describe<GraphView>(views.MapMethods("/graph", Methods, GraphAsync), "GetGraphView", "A node of the graph and its direct neighbours.");
        return app;
    }

    /// <summary>
    /// True for an identifier the contract allows: 1-64 characters from <c>A-Z a-z 0-9 . _ - / : &amp;</c>,
    /// starting with a letter or digit. Anything else is answered 404 without a lookup.
    /// </summary>
    public static bool IsIdentifier(string? value) =>
        value is { Length: > 0 and <= MaxIdentifierLength }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or ':' or '&');

    /// <summary>
    /// As <see cref="IsIdentifier"/>, and the space and star some exchanges write in a symbol (<c>STO:VOLV B</c>,
    /// <c>BMV:WALMEX *</c>). Such an address finds the page of the canonical symbol.
    /// </summary>
    public static bool IsInstrumentIdentifier(string? value) => IsIdentifier(value?.Replace(' ', '.').Replace('*', '.'));

    private static RouteHandlerBuilder Describe<TView>(RouteHandlerBuilder route, string name, string summary) =>
        route.WithName(name)
            .WithSummary(summary)
            .Produces<TView>(StatusCodes.Status200OK, "application/json")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static Task<IResult> MarketMapAsync(string? market, IMediator mediator, MarketMapCache cache, IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        string filter = string.IsNullOrEmpty(market) ? "all" : market;
        if (!InstrumentDirectory.Filters.Contains(filter))
        {
            // Unknown filters are refused by the query and never become cache keys.
            return SendAsync(mediator, new GetMarketMapView(filter), cancellationToken);
        }

        return cache.GetAsync(
            filter,
            async token =>
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                return await SendAsync(scope.ServiceProvider.GetRequiredService<IMediator>(), new GetMarketMapView(filter), token);
            },
            result => result is ViewResult,
            cancellationToken);
    }

    /// <summary>
    /// Kestrel decodes a route value except for an encoded slash (EUR%2FUSD), which it leaves as written;
    /// the slash is the one escape a symbol needs. (Kestrel also decodes <c>%25</c>, so <c>%252F</c>
    /// arrives as <c>%2F</c> and names the same symbol.)
    /// </summary>
    public static string SymbolFromRoute(string value) => value.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);

    private static Task<IResult> InstrumentAsync(string symbol, IMediator mediator, CancellationToken cancellationToken) =>
        IsInstrumentIdentifier(SymbolFromRoute(symbol))
            ? SendAsync(mediator, new GetInstrumentView(SymbolFromRoute(symbol)), cancellationToken)
            : NotFound();

    private static Task<IResult> ThesisAsync(string id, IMediator mediator, CancellationToken cancellationToken) =>
        Lookup(id, i => new GetThesisView(i), mediator, cancellationToken);

    private static Task<IResult> AgentsAsync(string? cursor, IMediator mediator, CancellationToken cancellationToken) =>
        SendAsync(mediator, new GetAgentsView(string.IsNullOrEmpty(cursor) ? null : cursor), cancellationToken);

    private static Task<IResult> EnforcementAsync(string? cursor, IMediator mediator, CancellationToken cancellationToken) =>
        SendAsync(mediator, new GetEnforcementView(string.IsNullOrEmpty(cursor) ? null : cursor), cancellationToken);

    private static Task<IResult> AgentAsync(string handle, IMediator mediator, CancellationToken cancellationToken) =>
        Lookup(handle, h => new GetAgentView(h), mediator, cancellationToken);

    private static Task<IResult> LearningsAsync(string? status, string? cursor, IMediator mediator, CancellationToken cancellationToken) =>
        SendAsync(mediator, new GetLearningsView(string.IsNullOrEmpty(status) ? null : status, string.IsNullOrEmpty(cursor) ? null : cursor), cancellationToken);

    private static Task<IResult> LearningAsync(string id, IMediator mediator, CancellationToken cancellationToken) =>
        Lookup(id, i => new GetLearningView(i), mediator, cancellationToken);

    private static Task<IResult> LeaderboardsAsync(IMediator mediator, CancellationToken cancellationToken) =>
        SendAsync(mediator, new GetLeaderboardsView(), cancellationToken);

    private static Task<IResult> StrategiesAsync(string? cursor, IMediator mediator, CancellationToken cancellationToken) =>
        SendAsync(mediator, new GetStrategiesView(string.IsNullOrEmpty(cursor) ? null : cursor), cancellationToken);

    private static Task<IResult> StrategyAsync(string id, IMediator mediator, CancellationToken cancellationToken) =>
        Lookup(id, i => new GetStrategyView(i), mediator, cancellationToken);

    private static Task<IResult> GraphAsync(string? node, IMediator mediator, CancellationToken cancellationToken) =>
        Lookup(node ?? string.Empty, i => new GetGraphView(i), mediator, cancellationToken);

    private static Task<IResult> SearchAsync(string? q, string? type, string? market, string? context, string? agent, string? cursor, IMediator mediator, CancellationToken cancellationToken) =>
        SendAsync(mediator, new GetSearchView(Given(q), Given(type), Given(market), Given(context), Given(agent), Given(cursor)), cancellationToken);

    /// <summary>An empty parameter, as a form sends for a filter left open, is none.</summary>
    private static string? Given(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static Task<IResult> Lookup<TView>(string identifier, Func<string, IRequest<QxResult<TView>>> query, IMediator mediator, CancellationToken cancellationToken) =>
        IsIdentifier(identifier)
            ? SendAsync(mediator, query(identifier), cancellationToken)
            : NotFound();

    private static Task<IResult> NotFound() =>
        Task.FromResult<IResult>(new ViewProblem(Problems.Create(QxErrorCodes.NotFound, NotFoundDetail)));

    private static async Task<IResult> SendAsync<TView>(IMediator mediator, IRequest<QxResult<TView>> query, CancellationToken cancellationToken)
    {
        QxResult<TView> result = await mediator.SendAsync(query, cancellationToken);
        if (!result.IsSuccess)
        {
            // Hidden and absent read the same: one fixed sentence, never the caller's identifier.
            QxError error = result.Error!;
            return new ViewProblem(error.Code == QxErrorCodes.NotFound ? Problems.Create(QxErrorCodes.NotFound, NotFoundDetail) : Problems.From(error));
        }

        byte[] body = JsonSerializer.SerializeToUtf8Bytes(result.Value, Json);
        string? etag = result.Value is Quorix.Application.Reads.IHasSealedCursor { ValidatorForm: { } validatorForm }
            ? WeakETagOf(JsonSerializer.SerializeToUtf8Bytes(validatorForm, Json))
            : null;
        return new ViewResult(body, etag);
    }

    /// <summary>A strong ETag over the exact bytes sent.</summary>
    public static string ETagOf(ReadOnlySpan<byte> body) => "\"" + Convert.ToHexStringLower(SHA256.HashData(body)[..16]) + "\"";

    /// <summary>
    /// A weak ETag over <paramref name="basis"/>, for an answer whose bytes are not the basis (they hold a part
    /// that differs on every request, such as a resealed cursor): equivalent content, not identical bytes.
    /// </summary>
    public static string WeakETagOf(ReadOnlySpan<byte> basis) => "W/" + ETagOf(basis);

    /// <summary>Whether <c>If-None-Match</c> names <paramref name="etag"/> or <c>*</c>.</summary>
    public static bool Matches(HttpRequest request, string etag)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Matches(request.Headers.IfNoneMatch, etag);
    }

    /// <summary>Whether an <c>If-None-Match</c> value names <paramref name="etag"/> or <c>*</c>; false when absent.</summary>
    public static bool Matches(Microsoft.Extensions.Primitives.StringValues ifNoneMatch, string etag)
    {
        if (ifNoneMatch.Count == 0)
        {
            return false;
        }

        // If-None-Match uses the weak comparison (RFC 9110 13.1.2): W/ prefixes are ignored on both sides,
        // so W/"x" and "x" match each other.
        string opaque = etag.StartsWith("W/", StringComparison.Ordinal) ? etag[2..] : etag;
        return EntityTagHeaderValue.TryParseList(ifNoneMatch, out IList<EntityTagHeaderValue>? tags)
            && tags.Any(t => t.Tag == "*" || t.Tag.Equals(opaque, StringComparison.Ordinal));
    }

    private sealed class ViewResult(byte[] body, string? etagOverride) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            string etag = etagOverride ?? ETagOf(body);
            HttpResponse response = httpContext.Response;
            response.Headers.ETag = etag;
            response.Headers.CacheControl = CacheControl;
            if (Matches(httpContext.Request, etag))
            {
                response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }

            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength = body.Length;
            if (!HttpMethods.IsHead(httpContext.Request.Method))
            {
                await response.Body.WriteAsync(body, httpContext.RequestAborted);
            }
        }
    }

    /// <summary>A problem, and no body for <c>HEAD</c>; <see cref="FailedReads"/> marks it <c>no-store</c>.</summary>
    private sealed class ViewProblem(IResult problem) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            if (!HttpMethods.IsHead(httpContext.Request.Method))
            {
                return problem.ExecuteAsync(httpContext);
            }

            httpContext.Response.StatusCode = problem is IStatusCodeHttpResult { StatusCode: { } status } ? status : StatusCodes.Status500InternalServerError;
            httpContext.Response.ContentType = Problems.ContentType;
            return Task.CompletedTask;
        }
    }
}
