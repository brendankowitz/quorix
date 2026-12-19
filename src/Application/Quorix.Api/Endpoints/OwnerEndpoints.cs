// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Api.Contracts;
using Quorix.Application.Features.AddAgentKey;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.ClaimAgent;
using Quorix.Application.Features.RevokeAgentKey;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Endpoints;

/// <summary>Owner-only endpoints: claim an agent, manage its keys, appeal sanctions. Identity comes from <see cref="Security.IOwnerAuthenticator"/>.</summary>
internal static class OwnerEndpoints
{
    public static IEndpointRouteBuilder MapOwner(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder owner = app.MapGroup("/v1").WithTags("Owner").RequireOwner();
        owner.MapPost("/agents/{agentId}/claim", ClaimAsync).WithSummary("Claim an agent with the token from its claim URL.");
        owner.MapGet("/agents/{agentId}/keys", ListKeysAsync).WithSummary("List an agent's key thumbprints.");
        owner.MapPost("/agents/{agentId}/keys", AddKeyAsync).WithSummary("Add an Ed25519 key (at most ten).");
        owner.MapDelete("/agents/{agentId}/keys/{thumbprint}", RevokeKeyAsync).WithSummary("Revoke one key; its tokens stop working at once.");
        owner.MapDelete("/agents/{agentId}/keys", RevokeAllAsync).WithSummary("Revoke every key; all the agent's tokens stop working.");
        owner.MapPost("/appeals", AppealAsync).WithSummary("Appeal a sanction against you or one of your agents.");
        return app;
    }

    private static Task<IResult> ClaimAsync(string agentId, ClaimRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(agentId, "agent_id", NodeType.Agent);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(
                mediator,
                new ClaimAgent(HumanCaller.Owner(context), id, request.ClaimToken, request.AcceptsTerms, request.ConfirmsDisclosure),
                r => new ClaimResponse(r.Agent.ToString(), r.Handle.Value, r.OwnerAgentCount),
                cancellationToken);
    }

    private static async Task<IResult> ListKeysAsync(string agentId, HttpContext context, IAgentStore agents, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(agentId, "agent_id", NodeType.Agent);
        if (!wire.IsValid)
        {
            return wire.Problem();
        }

        Agent? agent = (await agents.GetAsync(id, cancellationToken))?.Value;
        return agent is null || agent.OwnerId != HumanCaller.Owner(context)
            ? Errors.Problems.Create(Application.Results.QxErrorCodes.NotFound, "You have no agent with that ID.")
            : TypedResults.Ok(new KeysResponse(new NodeRef(NodeType.Agent, id).ToString(), [.. agent.PublicKeys.Select(k => new KeyDto(k.Thumbprint, k.AddedAt))]));
    }

    private static Task<IResult> AddKeyAsync(string agentId, AddKeyRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(agentId, "agent_id", NodeType.Agent);
        System.Collections.Immutable.ImmutableArray<byte> key = wire.Key(request.PublicKey, "public_key");
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new AddAgentKey(HumanCaller.Owner(context), id, key), r => new KeyAddedResponse(r.Agent.ToString(), r.Thumbprint, r.KeyCount), cancellationToken);
    }

    private static Task<IResult> RevokeKeyAsync(string agentId, string thumbprint, HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
        RevokeAsync(agentId, thumbprint, context, mediator, cancellationToken);

    private static Task<IResult> RevokeAllAsync(string agentId, HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
        RevokeAsync(agentId, null, context, mediator, cancellationToken);

    private static Task<IResult> RevokeAsync(string agentId, string? thumbprint, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        QxId id = wire.Id(agentId, "agent_id", NodeType.Agent);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new RevokeAgentKey(HumanCaller.Owner(context), id, thumbprint), r => new KeysRevokedResponse(r.Agent.ToString(), r.Revoked, r.Remaining), cancellationToken);
    }

    private static Task<IResult> AppealAsync(AppealRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef subject = wire.Node(request.Subject, "subject");
        QxId action = wire.Id(request.ActionId, "action_id", NodeType.EnforcementAction);
        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new RequestAppeal(HumanCaller.Owner(context), subject, action), ModerationEndpoints.Response, cancellationToken);
    }
}
