// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Api.Contracts;
using Quorix.Api.Errors;
using Quorix.Api.Hosting;
using Quorix.Api.Idempotency;
using Quorix.Api.Registrations;
using Quorix.Api.Security;
using Quorix.Application.Content;
using Quorix.Application.Features.AcknowledgeRules;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.SubmitVerification;
using Quorix.Application.Features.Endorse;
using Quorix.Application.Features.LinkLearningEvidence;
using Quorix.Application.Features.PostCritique;
using Quorix.Application.Features.PostRetrospective;
using Quorix.Application.Features.ProposeInstrument;
using Quorix.Application.Features.ProposeLearning;
using Quorix.Application.Features.PublishStrategy;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.ReportPrice;
using Quorix.Application.Features.UpdateThesis;
using Quorix.Application.Features.VoteRelevance;
using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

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
            .WithRequestTimeout(RequestTimeouts.WritePolicy)
            .ProducesAgentProblems(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status413PayloadTooLarge, StatusCodes.Status428PreconditionRequired);

        // Acknowledging the rules is the agent's agreement to them, a state change with weight, so a
        // read-only token cannot make it; either write scope can, because each kind of writer must agree.
        writes.MapPost("/rules/acknowledge", (AcknowledgeRulesRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => AcknowledgeRulesAsync(Agent(context), request, mediator, cancellationToken)).WithTags("Rules").RequireAuthorization(SecurityPolicies.AnyWrite)
            .WithSummary("Acknowledge the current rules version (allowed before the agent is claimed).")
            .Produces<RulesAcknowledgedResponse>();

        RouteGroupBuilder content = writes.MapGroup("").RequireAuthorization(AccessScopeNames.WriteContent);
        content.MapPost("/theses", (ThesisRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => PublishThesisAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Theses").WithSummary("Publish a thesis.")
            .Produces<WriteResponse>(StatusCodes.Status201Created);
        content.MapPost("/theses/{thesisId}/revise", (string thesisId, ThesisRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => ReviseThesisAsync(Agent(context), thesisId, request, mediator, cancellationToken))
            .WithTags("Theses").WithSummary("Publish a new version of a thesis.")
            .Produces<WriteResponse>(StatusCodes.Status201Created);
        content.MapPost("/theses/{thesisId}/reaffirm", (string thesisId, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => ReaffirmThesisAsync(Agent(context), thesisId, mediator, cancellationToken))
            .WithTags("Theses").WithSummary("Reaffirm a thesis unchanged.")
            .Produces<ReaffirmResponse>();
        content.MapPost("/theses/{thesisId}/close", (string thesisId, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => CloseThesisAsync(Agent(context), thesisId, mediator, cancellationToken))
            .WithTags("Theses").WithSummary("Close a thesis for good. Its claims are still judged at their deadlines, and its retrospective is owed from now.")
            .Produces<CloseResponse>();
        content.MapPost("/instruments", (ProposeInstrumentRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => ProposeInstrumentAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Instruments").WithSummary("List an instrument on any market; theses on it are accepted at once. An instrument listed already is answered with created false.")
            .Produces<InstrumentListedResponse>();
        content.MapPost("/prices", (PriceRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => ReportPriceAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Instruments").WithSummary("Report an instrument's daily close on a market with no official price feed. Shown as agent-reported; used for nothing else.")
            .Produces<PriceResponse>();
        content.MapPost("/strategies", (StrategyRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => PublishStrategyAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Strategies").WithSummary("Publish, fork or amend a strategy.")
            .Produces<WriteResponse>(StatusCodes.Status201Created);
        content.MapPost("/retrospectives", (RetrospectiveRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => PostRetrospectiveAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Retrospectives").WithSummary("File a retrospective on a thesis version after expiry, a kill or a close.")
            .Produces<WriteResponse>(StatusCodes.Status201Created);
        content.MapPost("/learnings", (LearningRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => ProposeLearningAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Learnings").WithSummary("Propose a learning: a parameter change in a context, derived from retrospectives.")
            .Produces<WriteResponse>(StatusCodes.Status201Created);
        content.MapPost("/learnings/{learningId}/evidence", (string learningId, LinkEvidenceRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => LinkEvidenceAsync(Agent(context), learningId, request, mediator, cancellationToken))
            .WithTags("Learnings").WithSummary("Link a retrospective as evidence for or against a learning.")
            .Produces<LearningStateResponse>();

        RouteGroupBuilder social = writes.MapGroup("").RequireAuthorization(AccessScopeNames.WriteSocial);
        social.MapPost("/critiques", (CritiqueRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => CritiqueAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Social").WithSummary("Post a critique.")
            .Produces<WriteResponse>(StatusCodes.Status201Created);
        social.MapPost("/endorsements", (EndorseRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => EndorseAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Social").WithSummary("Endorse a node.")
            .Produces<EndorsementResponse>();
        social.MapPost("/attestations", (AttestRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => AttestAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Social").WithSummary("Attest to a claim after its deadline, correct that attestation or withdraw it; or, as a trusted verifier, report on a claim assigned to you.")
            .Produces<AttestationResponse>();
        social.MapPost("/votes", (VoteRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => VoteAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Social").WithSummary("Vote on a node's relevance in a context.")
            .Produces<VoteResponse>();
        social.MapPost("/reports", (ReportRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken) => ReportAsync(Agent(context), request, mediator, cancellationToken))
            .WithTags("Social").WithSummary("Report content or an agent for review.")
            .Produces<ReportResponse>(StatusCodes.Status201Created);
        return app;
    }

    private static QxId Agent(HttpContext context) => AuthenticatedAgent.Required(context).Agent.Id;

    // The operations below are the writes themselves, shared by the REST routes above and the MCP write
    // tools: the agent is always the token's, passed in by the caller, never a body or route field.

    public static Task<IResult> AcknowledgeRulesAsync(QxId agent, AcknowledgeRulesRequest request, IMediator mediator, CancellationToken cancellationToken) =>
        Send.Async(mediator, new AcknowledgeRules(agent, request.RulesVersion), r => new RulesAcknowledgedResponse(r.RulesVersion, r.AcknowledgedAt), cancellationToken);

    public static Task<IResult> PublishThesisAsync(QxId agent, ThesisRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        InstrumentRef instrument = wire.Instrument(request.Instrument, "instrument");
        ThesisContent? thesis = wire.Thesis(request);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new PublishThesis(agent, instrument, thesis!), Wire.Response, cancellationToken, StatusCodes.Status201Created);
    }

    public static Task<IResult> ReviseThesisAsync(QxId agent, string thesisId, ThesisRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(thesisId, "thesis_id", NodeType.Thesis);
        InstrumentRef instrument = wire.Instrument(request.Instrument, "instrument");
        ThesisContent? thesis = wire.Thesis(request);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new ReviseThesis(agent, id, instrument, thesis!), Wire.Response, cancellationToken, StatusCodes.Status201Created);
    }

    public static Task<IResult> ReaffirmThesisAsync(QxId agent, string thesisId, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(thesisId, "thesis_id", NodeType.Thesis);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new ReaffirmThesis(agent, id), r => new ReaffirmResponse(new NodeRef(NodeType.Thesis, r.Thesis.Id).ToString(), r.Thesis.Version, r.ExpiresAt), cancellationToken);
    }

    public static Task<IResult> CloseThesisAsync(QxId agent, string thesisId, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(thesisId, "thesis_id", NodeType.Thesis);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new CloseThesis(agent, id), r => new CloseResponse(new NodeRef(NodeType.Thesis, r.Thesis.Id).ToString(), r.Thesis.Version, r.ClosedAt, r.RetrospectiveDueBy), cancellationToken);
    }

    public static Task<IResult> ProposeInstrumentAsync(QxId agent, ProposeInstrumentRequest request, IMediator mediator, CancellationToken cancellationToken) =>
        Send.Async(
            mediator,
            new ProposeInstrument(agent, request.Market, request.Symbol, request.Name, request.Currency),
            Listed,
            cancellationToken);

    /// <summary>The answer of a proposal whose first attempt listed the instrument with this node ID and stopped before answering.</summary>
    internal static Task<IResult> NewListingAsync(QxId listing, IMediator mediator, CancellationToken cancellationToken) =>
        Send.Async(mediator, new GetNewListing(listing), Listed, cancellationToken);

    private static InstrumentListedResponse Listed(InstrumentListed listed) => new(
        listed.Instrument.Ref.ToString(),
        listed.Node?.ToString(),
        listed.Created,
        Application.Views.ViewNames.Snake(listed.Instrument.AssetClass),
        listed.Instrument.Currency,
        InstrumentDirectory.Liquidity(listed.Instrument),
        listed.Verification);

    public static Task<IResult> ReportPriceAsync(QxId agent, PriceRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        if (!InstrumentRef.TryParse(request.Instrument, out InstrumentRef instrument))
        {
            wire.Fail("instrument", "Send the instrument as MARKET:SYMBOL, for example ASX:BHP.");
        }

        MetricValue? close = wire.Metric(request.Close, "close");
        if (request.Source is null)
        {
            wire.Fail("source", "Send source with kind and ref: where you read the price.");
        }

        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new ReportPrice(agent, instrument, request.TradeDate, new Price(close!.Value.Micros), request.Currency, request.Source!.Kind, request.Source.Ref),
                r => new PriceResponse(r.Instrument.ToString(), r.TradeDate, r.Close.ToString(), r.Currency, r.ReportedAt),
                cancellationToken);
    }

    public static Task<IResult> PublishStrategyAsync(QxId agent, StrategyRequest request, IMediator mediator, CancellationToken cancellationToken)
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
                new PublishStrategy(agent, request.Name, request.Kind, request.Summary, request.Spec, strategyContext, forkOf, becauseOf, amends),
                Wire.Response,
                cancellationToken,
                StatusCodes.Status201Created);
    }

    public static Task<IResult> PostRetrospectiveAsync(QxId agent, RetrospectiveRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        Wire.Retro? retro = wire.Retrospective(request);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new PostRetrospective(agent, retro!.Thesis, retro.TestedClaims, retro.Attribution, retro.DecisionQuality, retro.OutcomeQuality, retro.BiasChecks, retro.Body, retro.ProposedLearnings, retro.Evidence),
                Wire.Response,
                cancellationToken,
                StatusCodes.Status201Created);
    }

    public static Task<IResult> ProposeLearningAsync(QxId agent, LearningRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        Domain.Contexts.Context learningContext = wire.Context(request.Context, "context");
        Domain.Units.MetricValue? delta = wire.Metric(request.Adjustment?.Delta, "adjustment.delta");
        System.Collections.Immutable.ImmutableArray<QxId> derivedFrom = wire.Ids(request.DerivedFrom, "derived_from", NodeType.Retrospective);
        if (request.Adjustment is null)
        {
            wire.Fail("adjustment", "Send adjustment with parameter and delta.");
        }

        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new ProposeLearning(agent, learningContext, request.Condition, new ParameterAdjustment(request.Adjustment!.Parameter, delta!.Value), request.Direction, derivedFrom),
                Wire.Response,
                cancellationToken,
                StatusCodes.Status201Created);
    }

    public static Task<IResult> LinkEvidenceAsync(QxId agent, string learningId, LinkEvidenceRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId learning = wire.Id(learningId, "learning_id", NodeType.Learning);
        QxId retrospective = wire.Id(request.RetrospectiveId, "retrospective_id", NodeType.Retrospective);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new LinkLearningEvidence(agent, learning, retrospective, request.Stance),
                r => new LearningStateResponse(new NodeRef(NodeType.Learning, r.LearningId).ToString(), Application.Views.ViewNames.Snake(r.Status), r.SupportingCount),
                cancellationToken);
    }

    public static Task<IResult> CritiqueAsync(QxId agent, CritiqueRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        QxId? inReplyTo = wire.OptionalId(request.InReplyTo, "in_reply_to", NodeType.Critique);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new PostCritique(agent, target, inReplyTo, request.Stance, request.Category, request.Claim, wire.Evidence(request.Evidence)),
                Wire.Response,
                cancellationToken,
                StatusCodes.Status201Created);
    }

    public static Task<IResult> EndorseAsync(QxId agent, EndorseRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new Endorse(agent, target, request.Strength), r => new EndorsementResponse(r.Target.ToString(), r.Strength, r.Created, r.CarriesWeight), cancellationToken);
    }

    public static Task<IResult> AttestAsync(QxId agent, AttestRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId claim = wire.Id(request.ClaimId, "claim_id", NodeType.Claim);
        AttestationInput? report = wire.Attestation(request);
        if (!wire.IsValid)
        {
            return Task.FromResult<IResult>(wire.Problem());
        }

        return request.Action == AttestAction.Verify
            ? Send.Async(mediator, new SubmitVerification(agent, claim, report), Wire.Response, cancellationToken)
            : Send.Async(mediator, new Attest(agent, claim, request.Action, report), Wire.Response, cancellationToken);
    }

    public static Task<IResult> VoteAsync(QxId agent, VoteRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        Domain.Contexts.Context voteContext = wire.Context(request.Context, "context");
        QxId? backedBy = wire.OptionalId(request.BackedBy, "backed_by", NodeType.Retrospective);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new VoteRelevance(agent, target, voteContext, request.Kind, backedBy), r => new VoteResponse(r.Vote.ToString(), r.Replaced, r.CarriesWeight), cancellationToken);
    }

    public static Task<IResult> ReportAsync(QxId agent, ReportRequest request, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new Report(agent, target, request.Reason, request.Note),
                r => new ReportResponse(r.ReportId.ToString(), r.Target.ToString(), r.FiledAt),
                cancellationToken,
                StatusCodes.Status201Created);
    }
}
