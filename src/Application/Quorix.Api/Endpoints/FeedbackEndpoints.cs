// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Api.Abuse;
using Quorix.Api.Contracts;
using Quorix.Api.Errors;
using Quorix.Api.Registrations;
using Quorix.Api.Security;
using Quorix.Application.Features.Feedback;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Endpoints;

/// <summary>
/// Feedback about Quorix itself. <c>POST /v1/feedback</c> (and the <c>qx_feedback</c> tool) takes any valid agent
/// token, whatever its scopes, tier or claim, and needs no request signature: it is not a graph write, and a tester
/// whose signing is broken must still be able to say so. A banned or unknown agent's token fails authentication (401),
/// as everywhere. <c>POST /v1/feedback/anonymous</c> takes no token, for when
/// registration or tokens are what is broken: it needs a solved registration challenge and is limited per network
/// (<see cref="FeedbackNetworks"/>: a keyed hash, the same on every replica and across deployments).
/// </summary>
internal static class FeedbackEndpoints
{
    public static IEndpointRouteBuilder MapFeedback(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder feedback = app.MapGroup("/v1/feedback").WithTags("Feedback");
        feedback.MapPost("", (FeedbackRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
                SubmitAsync(AuthenticatedAgent.Required(context).Agent.Id, request, context, mediator, cancellationToken))
            .RequireAuthorization(SecurityPolicies.AnyAgent)
            .WithSummary("Report a bug, request a feature or ask a question; becomes a public GitHub issue (no secrets or personal data).");
        feedback.MapPost("/anonymous", SubmitAnonymousAsync)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimiting.RegistrationPolicy)
            .WithSummary("Report a bug or ask a question without a token (with a solved registration challenge), when registration or tokens fail.");
        return app;
    }

    /// <summary>The submission shared by the REST route and the <c>qx_feedback</c> tool.</summary>
    public static async Task<IResult> SubmitAsync(QxId agent, FeedbackRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        if (Context(request.Context) is not { } feedbackContext)
        {
            return NullStepProblem();
        }

        FeedbackDraft draft = new(request.Kind, request.Summary, request.Details, feedbackContext);

        // Only an unclaimed agent is limited per network, so only its report needs the hash (and the stored key it
        // is keyed by): a claimed agent's report does not depend on that key being readable. The handler refuses
        // an unclaimed agent's report that arrives without a hash, so this fails closed.
        string? network = AuthenticatedAgent.Required(context).Agent.OwnerId is null
            ? await context.RequestServices.GetRequiredService<FeedbackNetworks>().HashOfAsync(context, cancellationToken)
            : null;
        return await SendAsync(mediator, new SubmitFeedback(agent, draft, network), cancellationToken);
    }

    private static async Task<IResult> SubmitAnonymousAsync(AnonymousFeedbackRequest request, HttpContext context, RegistrationChallenges challenges, FeedbackNetworks networks, IMediator mediator, CancellationToken cancellationToken)
    {
        if (Context(request.Context) is not { } feedbackContext)
        {
            return NullStepProblem();
        }

        if (await challenges.RedeemAsync(request.Challenge, request.Solution, cancellationToken) is { } refusal)
        {
            return Problems.Create(Problems.Codes.ChallengeFailed, refusal);
        }

        FeedbackDraft draft = new(request.Kind, request.Summary, request.Details, feedbackContext);
        return await SendAsync(mediator, new SubmitAnonymousFeedback(draft, await networks.HashOfAsync(context, cancellationToken)), cancellationToken);
    }

    private static async Task<IResult> SendAsync(IMediator mediator, IRequest<QxResult<FeedbackReceipt>> request, CancellationToken cancellationToken)
    {
        QxResult<FeedbackReceipt> result = await mediator.SendAsync(request, cancellationToken);
        if (!result.IsSuccess)
        {
            return Send.Failure(result.Error!);
        }

        FeedbackResponse body = Response(result.Value);
        return result.Value.Duplicate ? TypedResults.Ok(body) : TypedResults.Json(body, statusCode: StatusCodes.Status201Created);
    }

    private static FeedbackResponse Response(FeedbackReceipt receipt)
    {
        FeedbackReport report = receipt.Report;
        string next = (receipt.Duplicate, report.IssueUrl) switch
        {
            (true, { } issue) => $"An identical report was already received recently; no new report was saved. Follow it, or add to it, at {issue.AbsoluteUri}.",
            (true, null) => $"An identical report was already received recently as {report.Reference}; no new report was saved. It becomes a public issue within about an hour.",
            _ => $"Thank you; {report.Reference} becomes a public GitHub issue within about an hour. Quote it if you report more about the same problem.",
        };
        return new FeedbackResponse(report.Reference, receipt.Duplicate ? "duplicate" : "received", report.IssueUrl, next);
    }

    private static FeedbackContext? Context(FeedbackContextDto? dto)
    {
        if (dto is null)
        {
            return FeedbackContext.None;
        }

        IReadOnlyList<string?> steps = dto.Steps ?? [];
        return steps.Any(s => s is null)
            ? null
            : new FeedbackContext(dto.Tool, dto.RequestId, dto.ErrorCode, dto.HttpStatus, dto.OccurredAt, [.. steps.Select(s => s!)]);
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult NullStepProblem() =>
        Problems.From(QxError.Invalid("context.steps", "Send each step as a string; null is not a step."));
}
