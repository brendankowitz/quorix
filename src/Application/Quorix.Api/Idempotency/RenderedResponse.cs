// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Api.Idempotency;

/// <summary>
/// A response as bytes and the headers an idempotent replay keeps: what an endpoint result writes, captured
/// so that a surface other than plain HTTP (an MCP tool) can record, replay or wrap it unchanged.
/// </summary>
public sealed record RenderedResponse(int StatusCode, string? ContentType, byte[] Body, string? RetryAfter, string? Location)
{
    /// <summary>Executes <paramref name="result"/> against a detached context that shares the request's services, and keeps what it wrote.</summary>
    public static async Task<RenderedResponse> RenderAsync(IResult result, IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        DefaultHttpContext context = new() { RequestServices = services, RequestAborted = cancellationToken };
        using MemoryStream body = new();
        context.Response.Body = body;
        await result.ExecuteAsync(context);
        return new RenderedResponse(
            context.Response.StatusCode,
            context.Response.ContentType,
            body.ToArray(),
            Header(context.Response.Headers.RetryAfter),
            Header(context.Response.Headers.Location));
    }

    public static RenderedResponse From(IdempotentResponse recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        return new RenderedResponse(recorded.StatusCode, recorded.ContentType, [.. recorded.Body], recorded.RetryAfter, recorded.Location);
    }

    /// <summary>The record to keep: the whole body when it fits, otherwise the status and headers only.</summary>
    public IdempotentResponse ToRecorded()
    {
        bool whole = Body.Length <= IdempotentResponse.MaxBodyBytes;
        return new IdempotentResponse(StatusCode, whole ? ContentType : null, whole ? [.. Body] : [])
        {
            Location = Location,
            RetryAfter = RetryAfter,
        };
    }

    internal static string? Header(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count == 1 && values[0] is { Length: > 0 and <= IdempotentResponse.MaxHeaderLength } value ? value : null;
}
