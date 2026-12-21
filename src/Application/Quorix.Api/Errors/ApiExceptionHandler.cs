// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Options;
using Quorix.Api.Hosting;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Quorix.Api.Errors;

/// <summary>
/// Turns exceptions into problem details without exposing their messages: malformed JSON is a 400, a
/// missing setting a 503, an over-long enforcement history a 403 for moderator review, and anything else
/// a 500 that is logged with its trace ID.
/// </summary>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);
        // The endpoint name, not the path: the path carries caller-chosen text. The exception handler
        // middleware clears the request's endpoint before calling handlers; the feature keeps it.
        Endpoint? endpoint = httpContext.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? httpContext.GetEndpoint();
        ProblemHttpResult problem = ProblemFor(WithContract(exception, endpoint, httpContext.RequestServices), logger, endpoint?.DisplayName ?? "no endpoint");
        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        httpContext.Response.Clear();
        await problem.ExecuteAsync(httpContext);
        return true;
    }

    /// <summary>
    /// The problem that answers <paramref name="exception"/>, logged under <paramref name="source"/> when it
    /// is the server's fault. The MCP tools answer their exceptions with it too, so a tool and its REST route
    /// fail with the same problem.
    /// </summary>
    internal static ProblemHttpResult ProblemFor(Exception exception, ILogger logger, string source)
    {
        (string code, string detail, IReadOnlyList<FieldProblem>? errors) = Classify(exception);
        if (code == Problems.Codes.ServerError || code == Problems.Codes.NotConfigured || code == Problems.Codes.ReviewRequired || code == Problems.Codes.Unavailable)
        {
            logger.LogError(exception, "Request to {Endpoint} failed with {Code}.", source, code);
        }

        return Problems.Create(code, detail, code == Problems.Codes.Unavailable ? TimeSpan.FromSeconds(5) : null, errors);
    }

    // A body the binder could not read, with the endpoint's body contract attached, so its problem names fields in
    // the contract's terms only.
    private static Exception WithContract(Exception exception, Endpoint? endpoint, IServiceProvider services) =>
        Find<JsonException>(exception) is { } json
            && Find<BodyBindingException>(exception) is null
            && endpoint?.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType is { } contract
            ? new BodyBindingException(services.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions.GetTypeInfo(contract), json)
            : exception;

    /// <summary>The status <see cref="TryHandleAsync"/> answers <paramref name="exception"/> with, for code that must count the response before it is written.</summary>
    public static int StatusFor(Exception exception) => Problems.StatusOf(Classify(exception).Code);

    private static (string Code, string Detail, IReadOnlyList<FieldProblem>? Errors) Classify(Exception exception) =>
        Find<InstanceUnavailableException>(exception) is not null
        ? (Problems.Codes.Unavailable, "This server is starting or lost its ID instance; retry shortly.", null)
        : Find<ServiceNotConfiguredException>(exception) is not null
        ? (Problems.Codes.NotConfigured, "This deployment is missing a setting this request needs; operators have been told.", null)
        : Find<EnforcementHistoryTooLongException>(exception) is not null
            ? (Problems.Codes.ReviewRequired, "This subject's enforcement history needs a moderator's review before any further decision; contact support.", null)
            : Find<BadHttpRequestException>(exception) is { StatusCode: StatusCodes.Status413PayloadTooLarge }
                ? (Problems.Codes.PayloadTooLarge, "The request body is too large.", null)
            : Find<BodyBindingException>(exception) is { } binding
                ? JsonBodyProblem.Describe(binding.Json, binding.Contract)
            : Find<JsonException>(exception) is { } json
                ? JsonBodyProblem.Describe(json, contract: null)
            : Find<BadHttpRequestException>(exception) is not null
                ? ("invalid", JsonBodyProblem.GenericDetail, null)
                : (Problems.Codes.ServerError, "The server failed; retry later. If it persists, report it with qx_feedback, putting request_id in context.request_id.", null);

    private static T? Find<T>(Exception exception)
        where T : Exception
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }
}
