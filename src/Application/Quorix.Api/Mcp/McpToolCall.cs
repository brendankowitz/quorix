// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using System.Text.Json;
using Medino;
using Microsoft.Extensions.Primitives;
using Quorix.Api.Endpoints;
using Quorix.Api.Errors;
using Quorix.Api.Idempotency;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Mcp;

/// <summary>
/// One <c>tools/call</c> as the tools see it: the calling agent (always the token's), the arguments exactly as
/// the gate read them from the request body, and the request's services. Reads run through
/// <see cref="AgentReadAnswer"/> and writes through <see cref="IdempotentRequests"/>, the same code as the REST
/// mirror, and every answer is the REST answer's status and body.
/// </summary>
internal sealed class McpToolCall(HttpContext http, McpToolSpec tool, QxId agent, string argumentsJson, JsonSerializerOptions json, CancellationToken cancellationToken)
{
    public McpToolSpec Tool => tool;

    public QxId Agent => agent;

    /// <summary>The <c>arguments</c> member of the request as sent, or <c>{}</c> when absent.</summary>
    public string ArgumentsJson => argumentsJson;

    public IServiceProvider Services => http.RequestServices;

    /// <summary>The HTTP request carrying the call, for tools that read more of it than the agent (the caller's network).</summary>
    public HttpContext Http => http;

    public IMediator Mediator => Services.GetRequiredService<IMediator>();

    public CancellationToken CancellationToken => cancellationToken;

    /// <summary>
    /// The arguments as <typeparamref name="T"/>, bound with the API's JSON options: a missing required member,
    /// an unknown member or a wrong type throws <see cref="JsonException"/>, which answers 400 <c>invalid</c>
    /// exactly as the REST body binder does.
    /// </summary>
    public T Bind<T>()
    {
        try
        {
            return JsonSerializer.Deserialize<T>(argumentsJson, json) ?? throw new JsonException("The arguments must be a JSON object.");
        }
        catch (JsonException exception)
        {
            // The tool's contract goes with the failure, so its problem names fields in the contract's terms only.
            throw new BodyBindingException(json.GetTypeInfo(typeof(T)), exception);
        }
    }

    public Task<McpToolAnswer> ReadAsync<TResult>(IRequest<QxResult<TResult>> query, IReadArguments arguments, bool charged = true)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return AnswerAsync(AgentReadAnswer.RunAsync(
            Services,
            query,
            charged ? new ChargeRead(agent) : null,
            arguments.IfNoneMatch is { } etag ? new StringValues(etag) : StringValues.Empty,
            cancellationToken));
    }

    public Task<McpToolAnswer> RefuseAsync(QxError error) => ProblemAsync(Problems.From(error));

    /// <summary>
    /// Runs a write. With an <c>Idempotency-Key</c> header (covered by the request's signature) it runs under
    /// the REST rules for that key; the request it is compared with is the tool and its arguments, so the
    /// same key sent to the REST route with the same body is a different request (409).
    /// </summary>
    public async Task<McpToolAnswer> WriteAsync(Func<Task<IResult>> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        string? key = http.Request.Headers[IdempotencyMiddleware.HeaderName];
        if (key is null)
        {
            return McpToolAnswer.From(await ExecuteAsync());
        }

        if (!IdempotentRequests.IsValidKey(key))
        {
            return await ProblemAsync(Problems.Create(QxErrorCodes.Invalid, IdempotentRequests.InvalidKeyMessage));
        }

        ContentHash requestHash = ContentHash.Of(Encoding.UTF8.GetBytes($"mcp:{tool.Name}\n{argumentsJson}"));
        IdempotentOutcome outcome = await IdempotentRequests.RunAsync(Services, agent, key, requestHash, ExecuteAsync, cancellationToken);
        return outcome switch
        {
            IdempotentOutcome.Executed executed => McpToolAnswer.From(executed.Response),
            IdempotentOutcome.Replayed replayed => McpToolAnswer.From(replayed.Response) with { Replayed = true },
            IdempotentOutcome.Refused refused => await ProblemAsync(Problems.Create(refused.Code, refused.Detail, refused.RetryAfter)),
            IdempotentOutcome.Failed failed => await RefuseAsync(failed.Error),
            _ => throw new InvalidOperationException("Unknown idempotency outcome."),
        };

        async Task<RenderedResponse> ExecuteAsync() => await RenderedResponse.RenderAsync(await write(), Services, cancellationToken);
    }

    /// <summary>Runs a tool that is not a graph write, without idempotency handling, and answers its REST answer.</summary>
    public async Task<McpToolAnswer> SendAsync(Func<Task<IResult>> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        return McpToolAnswer.From(await RenderedResponse.RenderAsync(await send(), Services, cancellationToken));
    }

    public async Task<McpToolAnswer> ProblemAsync(IResult problem) =>
        McpToolAnswer.From(await RenderedResponse.RenderAsync(problem, Services, CancellationToken.None));

    private async Task<McpToolAnswer> AnswerAsync(Task<AgentReadAnswer> running)
    {
        AgentReadAnswer answer = await running;
        return answer.Error is { } error ? await RefuseAsync(error)
            : answer.NotModified ? new McpToolAnswer(StatusCodes.Status304NotModified, null) { ETag = answer.ETag }
            : new McpToolAnswer(StatusCodes.Status200OK, answer.Body) { ETag = answer.ETag };
    }
}
