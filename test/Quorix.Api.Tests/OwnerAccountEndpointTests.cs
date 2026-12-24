// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using NSec.Cryptography;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>The account page's calls when an enforcement history on the account is too long to read.</summary>
public sealed class OwnerAccountEndpointTests(PasskeyApi api) : IClassFixture<PasskeyApi>
{
    private readonly ApiFactory _factory = api.Factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(NodeType.Agent)]
    [InlineData(NodeType.Owner)]
    public async Task GivenAHistoryOverTheLimit_WhenTheOwnerUsesTheAccount_ThenKeysAndPasskeysWorkAndNothingIsGrantedOnIt(NodeType kind)
    {
        // Arrange: a moderator with an agent.
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        (await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true })).Dispose();
        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(new SetModerator(QxId.Parse(owner.OwnerId!["ow_".Length..]), true, "github:operator", 1), Ct)).IsSuccess.ShouldBeTrue();
        }

        JsonObject before = await AccountAsync(owner);
        ((bool)before["is_moderator"]!).ShouldBeTrue();
        ((bool)before["sanctions_missing"]!).ShouldBeFalse();
        string tier = ((string?)before["agents"]![0]!["tier"]).ShouldNotBeNull();

        NodeRef subject = NodeRef.Parse(kind == NodeType.Agent ? agent.AgentId : owner.OwnerId!);
        IEnforcementStore enforcement = _factory.Services.GetRequiredService<IEnforcementStore>();
        IQxIdGenerator ids = _factory.Services.GetRequiredService<IQxIdGenerator>();
        for (int i = 0; i <= EnforcementHistory.MaxActions; i++)
        {
            await enforcement.AppendAsync(new EnforcementAction(ids.NewId(), subject, SanctionStep.Notice, "spam", [subject], DecisionMaker.Automated, [], _factory.Clock.GetUtcNow(), null, AppealState.None, null), Ct);
        }

        using Key second = TestAgent.NewKey();

        // Act
        JsonObject account = await AccountAsync(owner);
        using HttpResponseMessage added = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/keys", new { public_key = TestAgent.PublicKeyText(second) });
        using HttpResponseMessage revoked = await owner.SendAsync(HttpMethod.Delete, $"/v1/agents/{agent.AgentId}/keys/{agent.Thumbprint}");
        using HttpResponseMessage passkey = await owner.SendAsync(HttpMethod.Post, "/v1/owners/me/passkeys/options");
        using HttpResponseMessage moderation = await owner.SendAsync(HttpMethod.Get, "/v1/moderation/network-sanctions");
        JsonObject after = await AccountAsync(owner);

        // Assert
        ((bool)account["sanctions_missing"]!).ShouldBeTrue();
        account["sanctions"]!.AsArray().ShouldBeEmpty();
        ((string?)account["agents"]![0]!["tier"]).ShouldBeNull($"it was {tier}");
        account["passkeys"]!.AsArray().Count.ShouldBe(1);
        added.StatusCode.ShouldBe(HttpStatusCode.OK, await added.Content.ReadAsStringAsync(Ct));
        revoked.StatusCode.ShouldBe(HttpStatusCode.OK, await revoked.Content.ReadAsStringAsync(Ct));
        passkey.StatusCode.ShouldBe(HttpStatusCode.OK, await passkey.Content.ReadAsStringAsync(Ct));
        after["agents"]![0]!["keys"]!.AsArray().ShouldHaveSingleItem()!["thumbprint"]!.ToString().ShouldNotBe(agent.Thumbprint);

        // The moderator role depends on the owner's own history: unread, it is neither offered nor honoured.
        ((bool)account["is_moderator"]!).ShouldBe(kind == NodeType.Agent);
        moderation.IsSuccessStatusCode.ShouldBe(kind == NodeType.Agent);
    }

    private static async Task<JsonObject> AccountAsync(OwnerBrowser owner)
    {
        using HttpResponseMessage response = await owner.SendAsync(HttpMethod.Get, "/v1/owners/me");
        JsonObject body = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        return body;
    }
}
