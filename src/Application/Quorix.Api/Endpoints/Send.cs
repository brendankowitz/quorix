// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Api.Errors;
using Quorix.Application.Results;

namespace Quorix.Api.Endpoints;

/// <summary>Sends a request through the mediator and maps the result: success to a DTO, failure to a problem.</summary>
internal static class Send
{
    public static async Task<IResult> Async<TResult>(IMediator mediator, IRequest<QxResult<TResult>> request, Func<TResult, object> map, CancellationToken cancellationToken, int status = StatusCodes.Status200OK)
    {
        QxResult<TResult> result = await mediator.SendAsync(request, cancellationToken);
        if (!result.IsSuccess)
        {
            return new RetryAfterResult(Problems.From(result.Error!), result.Error!.RetryAfter);
        }

        object body = map(result.Value);
        return status == StatusCodes.Status201Created ? TypedResults.Json(body, statusCode: status) : TypedResults.Ok(body);
    }

    /// <summary>A problem result that also sets <c>Retry-After</c>.</summary>
    private sealed class RetryAfterResult(IResult inner, TimeSpan? retryAfter) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            if (retryAfter is { } wait)
            {
                httpContext.Response.Headers.RetryAfter = Problems.Seconds(wait).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return inner.ExecuteAsync(httpContext);
        }
    }
}
