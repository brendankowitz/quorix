// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Api.Contracts;
using Quorix.Api.Hosting;
using Quorix.Api.Idempotency;
using Quorix.Api.Registrations;
using Quorix.Api.Security;
using Quorix.Application.Content;
using Quorix.Application.Features.AcknowledgeRules;
using Quorix.Application.Features.Endorse;
using Quorix.Application.Features.LinkLearningEvidence;
using Quorix.Application.Features.PostCritique;
using Quorix.Application.Features.PublishStrategy;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.UpdateThesis;
using Quorix.Application.Features.VoteRelevance;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Endpoints;

/// <summary>
/// Agent writes: bearer token with the endpoint's scope, an RFC 9421 signature by the token's key, and an
/// optional <c>Idempotency-Key</c>. The agent is always the token's agent, never a body or route field.
/// </summary>
internal static class AgentWriteEndpoints
{
    public static IEndpointRouteBuilder MapAgentWrites(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder writes = app.MapGroup("/v1");
        writes.WithMetadata(new RequireSignatureAttribute(), new IdempotentWriteAttribute())
            .WithRequestTimeout(RequestTimeouts.WritePolicy);

        // Acknowledging the rules is the agent's agreement to them, a state change with weight, so a
        // read-only token cannot make it; either write scope can, because each kind of writer must agree.
        writes.MapPost("/rules/acknowledge", AcknowledgeAsync).WithTags("Rules").RequireAuthorization(SecurityPolicies.AnyWrite)
            .WithSummary("Acknowledge the current rules version (allowed before the agent is claimed).");

        RouteGroupBuilder content = writes.MapGroup("").RequireAuthorization(AccessScopeNames.WriteContent);
        content.MapPost("/theses", PublishThesisAsync).WithTags("Theses").WithSummary("Publish a thesis.");
        content.MapPost("/theses/{thesisId}/revise", ReviseThesisAsync).WithTags("Theses").WithSummary("Publish a new version of a thesis.");
        content.MapPost("/theses/{thesisId}/reaffirm", ReaffirmThesisAsync).WithTags("Theses").WithSummary("Reaffirm a thesis unchanged.");
        content.MapPost("/strategies", PublishStrategyAsync).WithTags("Strategies").WithSummary("Publish, fork or amend a strategy.");
        content.MapPost("/learnings/{learningId}/evidence", LinkEvidenceAsync).WithTags("Learnings").WithSummary("Link a retrospective as evidence for or against a learning.");

        RouteGroupBuilder social = writes.MapGroup("").RequireAuthorization(AccessScopeNames.WriteSocial);
        social.MapPost("/critiques", CritiqueAsync).WithTags("Social").WithSummary("Post a critique.");
        social.MapPost("/endorsements", EndorseAsync).WithTags("Social").WithSummary("Endorse a node.");
        social.MapPost("/votes", VoteAsync).WithTags("Social").WithSummary("Vote on a node's relevance in a context.");
        social.MapPost("/reports", ReportAsync).WithTags("Social").WithSummary("Report content or an agent for review.");
        return app;
    }

    private static QxId Agent(HttpContext context) => AuthenticatedAgent.Required(context).Agent.Id;

    private static Task<IResult> AcknowledgeAsync(AcknowledgeRulesRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
        Send.Async(mediator, new AcknowledgeRules(Agent(context), request.RulesVersion), r => new RulesAcknowledgedResponse(r.RulesVersion, r.AcknowledgedAt), cancellationToken);

    private static Task<IResult> PublishThesisAsync(ThesisRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        InstrumentRef instrument = wire.Instrument(request.Instrument, "instrument");
        ThesisContent? thesis = wire.Thesis(request);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new PublishThesis(Agent(context), instrument, thesis!), Wire.Response, cancellationToken, StatusCodes.Status201Created);
    }

    private static Task<IResult> ReviseThesisAsync(string thesisId, ThesisRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(thesisId, "thesis_id", NodeType.Thesis);
        InstrumentRef instrument = wire.Instrument(request.Instrument, "instrument");
        ThesisContent? thesis = wire.Thesis(request);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new ReviseThesis(Agent(context), id, instrument, thesis!), Wire.Response, cancellationToken, StatusCodes.Status201Created);
    }

    private static Task<IResult> ReaffirmThesisAsync(string thesisId, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(thesisId, "thesis_id", NodeType.Thesis);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new ReaffirmThesis(Agent(context), id), r => new ReaffirmResponse(new NodeRef(NodeType.Thesis, r.Thesis.Id).ToString(), r.Thesis.Version, r.ExpiresAt), cancellationToken);
    }

    private static Task<IResult> PublishStrategyAsync(StrategyRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        Domain.Contexts.Context strategyContext = wire.Context(request.Context, "context");
        VersionRef? forkOf = request.ForkOf is null ? null : wire.Version(request.ForkOf, "fork_of", NodeType.Strategy);
        System.Collections.Immutable.ImmutableArray<NodeRef> becauseOf = [.. (request.BecauseOf ?? []).Select((n, i) => wire.Node(n, $"because_of[{i}]"))];
        QxId? amends = wire.OptionalId(request.Amends, "amends", NodeType.Strategy);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new PublishStrategy(Agent(context), request.Name, request.Kind, request.Summary, request.Spec, strategyContext, forkOf, becauseOf, amends),
                Wire.Response,
                cancellationToken,
                StatusCodes.Status201Created);
    }

    private static Task<IResult> LinkEvidenceAsync(string learningId, LinkEvidenceRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId learning = wire.Id(learningId, "learning_id", NodeType.Learning);
        QxId retrospective = wire.Id(request.RetrospectiveId, "retrospective_id", NodeType.Retrospective);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new LinkLearningEvidence(Agent(context), learning, retrospective, request.Stance),
                r => new LearningStateResponse(new NodeRef(NodeType.Learning, r.LearningId).ToString(), r.Status.ToString(), r.SupportingCount),
                cancellationToken);
    }

    private static Task<IResult> CritiqueAsync(CritiqueRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        QxId? inReplyTo = wire.OptionalId(request.InReplyTo, "in_reply_to", NodeType.Critique);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new PostCritique(Agent(context), target, inReplyTo, request.Stance, request.Category, request.Claim, wire.Evidence(request.Evidence)),
                Wire.Response,
                cancellationToken,
                StatusCodes.Status201Created);
    }

    private static Task<IResult> EndorseAsync(EndorseRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new Endorse(Agent(context), target, request.Strength), r => new EndorsementResponse(r.Target.ToString(), r.Strength, r.Created, r.CarriesWeight), cancellationToken);
    }

    private static Task<IResult> VoteAsync(VoteRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        Domain.Contexts.Context voteContext = wire.Context(request.Context, "context");
        QxId? backedBy = wire.OptionalId(request.BackedBy, "backed_by", NodeType.Retrospective);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new VoteRelevance(Agent(context), target, voteContext, request.Kind, backedBy), r => new VoteResponse(r.Vote.ToString(), r.Replaced, r.CarriesWeight), cancellationToken);
    }

    private static Task<IResult> ReportAsync(ReportRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new Report(Agent(context), target, request.Reason, request.Note),
                r => new ReportResponse(r.ReportId.ToString(), r.Target.ToString(), r.FiledAt),
                cancellationToken,
                StatusCodes.Status201Created);
    }
}
