// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Medino;
using Microsoft.AspNetCore.Mvc;
using Quorix.Api.Abuse;
using Quorix.Api.Contracts;
using Quorix.Application.Features.AgentSanctions;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.NetworkSanctions;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Endpoints;

/// <summary>Moderator endpoints: agent sanctions, open appeals and their decisions, and network sanctions. Identity comes from <see cref="Security.IModeratorAuthenticator"/>.</summary>
internal static class ModerationEndpoints
{
    public static IEndpointRouteBuilder MapModeration(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder moderation = app.MapGroup("/v1/moderation").WithTags("Moderation").RequireModerator();
        moderation.MapPost("/sanctions", SanctionAsync).WithSummary("Restrict, suspend or ban an agent.");
        moderation.MapGet("/appeals", ListAppealsAsync).WithSummary("Open appeals, oldest first.");
        moderation.MapPost("/appeals/decision", DecideAsync).WithSummary("Decide an open appeal.");
        moderation.MapGet("/appeals/content", ReadContentAsync).WithSummary("Read the quarantined text of a content appeal.");
        moderation.MapGet("/network-sanctions", ListAsync).WithSummary("Network sanctions in force.");
        moderation.MapPost("/network-sanctions", ApplyAsync).WithSummary("Block or throttle a network for a while.");
        moderation.MapPost("/network-sanctions/{sanctionId}/lift", LiftAsync).WithSummary("Lift a network sanction early.");
        return app;
    }

    public static EnforcementResponse Response(EnforcementAction action) =>
        new(new NodeRef(NodeType.EnforcementAction, action.Id).ToString(), action.Subject.ToString(), action.Step.ToString(), action.ReasonCode, action.StartsAt, action.EndsAt, action.Appeal.ToString(),
            [.. action.Evidence.Select(node => node.ToString())]);

    public static NetworkSanctionResponse Response(NetworkSanction sanction) =>
        new(new NodeRef(NodeType.EnforcementAction, sanction.Id).ToString(), sanction.Network.ToString(), sanction.Action, sanction.ReasonCode, sanction.StartsAt, sanction.EndsAt,
            sanction.Supersedes is { } lifted ? new NodeRef(NodeType.EnforcementAction, lifted).ToString() : null);

    private static Task<IResult> SanctionAsync(AgentSanctionRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId agent = wire.Id(request.Agent, "agent", NodeType.Agent);
        SanctionStep? step = request.Action switch
        {
            "restrict" => SanctionStep.RateRestriction,
            "suspend" => SanctionStep.Suspension,
            "ban" => SanctionStep.AgentBan,
            _ => null,
        };
        if (step is null)
        {
            wire.Fail("action", "Set action to restrict, suspend or ban.");
        }

        ImmutableArray<NodeRef> evidence = [.. request.Evidence.Select((node, i) => wire.Node(node, $"evidence[{i}]"))];
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new SanctionAgent(HumanCaller.Moderator(context), agent, step!.Value, request.Days, request.ReasonCode, evidence),
                Response,
                cancellationToken,
                StatusCodes.Status201Created);
    }

    private static Task<IResult> ReadContentAsync(string subject, [FromQuery(Name = "action_id")] string actionId, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef node = wire.Node(subject, "subject");
        QxId action = wire.Id(actionId, "action_id", NodeType.EnforcementAction);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new GetQuarantinedContent(node, action),
                content => new QuarantinedContentResponse(
                    Response(content.Action),
                    content.Version,
                    content.AllVersions,
                    content.Agent,
                    [.. content.Texts.Select(text => new UntrustedTextDto(text.Field, text.Text.Text, text.Text.Provenance, text.Text.Trust, text.Text.TierName))]),
                cancellationToken);
    }

    private static Task<IResult> ListAppealsAsync(int? limit, string? cursor, HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
        Send.Async(
            mediator,
            new ListOpenAppeals(HumanCaller.Moderator(context), limit ?? ListOpenAppeals.MaxLimit, cursor),
            page => new OpenAppealPageResponse([.. page.Appeals.Select(Response)], page.NextCursor, page.Unreadable),
            cancellationToken);

    private static OpenAppealResponse Response(OpenAppealView appeal) => new(
        appeal.Sanction.Subject.ToString(),
        new NodeRef(NodeType.EnforcementAction, appeal.ActionId).ToString(),
        appeal.Sanction.Step.ToString(),
        appeal.Sanction.ReasonCode,
        appeal.Sanction.StartsAt,
        appeal.Sanction.EndsAt,
        [.. appeal.Sanction.Evidence.Select(node => node.ToString())],
        appeal.AppealedAt,
        appeal.NeedsAnotherModerator);

    private static Task<IResult> DecideAsync(AppealDecisionRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef subject = wire.Node(request.Subject, "subject");
        QxId action = wire.Id(request.ActionId, "action_id", NodeType.EnforcementAction);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new DecideAppeal(HumanCaller.Moderator(context), subject, action, request.Overturn), Response, cancellationToken);
    }

    private static async Task<IResult> ListAsync(INetworkSanctionStore store, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        TypedResults.Ok((await store.ListInForceAsync(timeProvider.GetUtcNow(), cancellationToken)).Select(Response).ToList());

    private static async Task<IResult> ApplyAsync(NetworkSanctionRequest request, HttpContext context, IMediator mediator, NetworkSanctionCache cache, CancellationToken cancellationToken)
    {
        Wire wire = new();
        if (!NetworkPrefix.TryParse(request.Network, out NetworkPrefix network))
        {
            wire.Fail("network", "Send an IPv4 or IPv6 network in CIDR form, such as 203.0.113.0/24.");
        }

        // Checked at the wire, so the field gets a precise error and no out-of-range span is ever built.
        if (request.DurationMinutes < NetworkSanctionPolicy.MinDuration.TotalMinutes || request.DurationMinutes > NetworkSanctionPolicy.MaxDuration.TotalMinutes)
        {
            wire.Fail("duration_minutes", $"Send {NetworkSanctionPolicy.MinDuration.TotalMinutes:0} to {NetworkSanctionPolicy.MaxDuration.TotalMinutes:0} minutes.");
        }

        if (!wire.IsValid)
        {
            return wire.Problem();
        }

        IResult result = await Send.Async(
            mediator,
            new ApplyNetworkSanction(HumanCaller.Moderator(context), network, request.Action, request.ReasonCode, TimeSpan.FromMinutes(request.DurationMinutes)),
            Response,
            cancellationToken,
            StatusCodes.Status201Created);
        await cache.RefreshAsync(cancellationToken);
        return result;
    }

    private static async Task<IResult> LiftAsync(string sanctionId, LiftNetworkSanctionRequest request, HttpContext context, IMediator mediator, NetworkSanctionCache cache, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(sanctionId, "sanction_id", NodeType.EnforcementAction);
        if (!wire.IsValid)
        {
            return wire.Problem();
        }

        IResult result = await Send.Async(mediator, new LiftNetworkSanction(HumanCaller.Moderator(context), id, request.ReasonCode), Response, cancellationToken);
        await cache.RefreshAsync(cancellationToken);
        return result;
    }
}
