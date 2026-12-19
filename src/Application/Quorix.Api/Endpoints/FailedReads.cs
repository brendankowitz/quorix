// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Endpoints;

/// <summary>
/// Marks every <c>GET</c> and <c>HEAD</c> answer other than a 2xx or a <c>304</c> <c>Cache-Control: no-store</c>,
/// whichever component wrote it: a query's problem, a view's 404, a validation 400, an authentication 401
/// or 403, a quota or rate-limit 429, a timeout or an unhandled 500. A 404 is cacheable by default
/// (RFC 9111 4.2.2), so without this a client or shared cache could keep answering "absent" for a node after
/// it becomes visible, or "refused" after a quota window resets. Successful reads set their own
/// revalidation policy (<see cref="AgentReadEndpoints.CacheControl"/>, <see cref="ViewEndpoints.CacheControl"/>).
/// </summary>
internal static class FailedReads
{
    public const string CacheControl = "no-store";

    /// <summary>Runs first, so it covers responses written by every later middleware and endpoint.</summary>
    public static Task Middleware(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.OnStarting(MarkIfFailed, context.Response);
        }

        return next(context);
    }

    private static Task MarkIfFailed(object state)
    {
        HttpResponse response = (HttpResponse)state;
        if (response.StatusCode is not (>= 200 and < 300 or StatusCodes.Status304NotModified))
        {
            response.Headers.CacheControl = CacheControl;
        }

        return Task.CompletedTask;
    }
}
