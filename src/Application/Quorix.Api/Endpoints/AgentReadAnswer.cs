// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Medino;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Quorix.Api.Endpoints;

/// <summary>
/// The outcome of one agent read, whichever surface asked: a refusal, a revalidation (<see cref="NotModified"/>),
/// or the answer's bytes with their ETag. The REST mirror and the MCP tools both run reads through
/// <see cref="RunAsync{TResult}"/>, so validation order, quota checks, the ETag and charging cannot differ
/// between them.
/// </summary>
internal sealed record AgentReadAnswer(QxError? Error, byte[]? Body, string? ETag)
{
    public bool NotModified => Error is null && Body is null;

    /// <summary>
    /// Checks the input without storage first (<see cref="IValidatedRead"/>), so the same malformed request
    /// gets the same refusal whatever the agent's quota and headers. Then, for a charged read, a
    /// non-consuming quota check: a revalidation consumes no quota, but revalidating requires remaining quota,
    /// because answering it still runs the query (the ETag is a hash of the answer). The answer is
    /// serialised with the API's JSON options and hashed into a strong ETag; an answer with a sealed cursor
    /// gets a weak ETag over its <see cref="IHasSealedCursor.ValidatorForm"/>, stable although its cursor (and
    /// so its bytes) are not;
    /// a matching <paramref name="ifNoneMatch"/> is a revalidation and is not charged; any other answer is
    /// charged atomically before it is returned.
    /// </summary>
    public static async Task<AgentReadAnswer> RunAsync<TResult>(
        IServiceProvider services,
        IRequest<QxResult<TResult>> query,
        ChargeRead? charge,
        StringValues ifNoneMatch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (query is IValidatedRead validated && validated.Validate(services.GetRequiredService<TimeProvider>().GetUtcNow()) is { } invalid)
        {
            return Refused(invalid);
        }

        IMediator mediator = services.GetRequiredService<IMediator>();
        if (charge is not null)
        {
            QxResult<ReadCharged> available = await mediator.SendAsync(new CheckReadQuota(charge.AgentId), cancellationToken);
            if (!available.IsSuccess)
            {
                return Refused(available.Error!);
            }
        }

        QxResult<TResult> result = await mediator.SendAsync(query, cancellationToken);
        if (!result.IsSuccess)
        {
            return Refused(result.Error!);
        }

        JsonSerializerOptions json = services.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions;
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(result.Value, json);
        string etag = result.Value is IHasSealedCursor { ValidatorForm: { } validatorForm }
            ? ViewEndpoints.WeakETagOf(JsonSerializer.SerializeToUtf8Bytes(validatorForm, json))
            : ViewEndpoints.ETagOf(body);
        if (ViewEndpoints.Matches(ifNoneMatch, etag))
        {
            return new AgentReadAnswer(null, null, etag);
        }

        if (charge is not null)
        {
            QxResult<ReadCharged> charged = await mediator.SendAsync(charge, cancellationToken);
            if (!charged.IsSuccess)
            {
                return Refused(charged.Error!);
            }
        }

        return new AgentReadAnswer(null, body, etag);
    }

    private static AgentReadAnswer Refused(QxError error) => new(error, null, null);
}
