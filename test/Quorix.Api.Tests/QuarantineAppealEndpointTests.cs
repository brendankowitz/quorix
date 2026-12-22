// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>The moderator read of quarantined text, including the query name the page sends.</summary>
public sealed class QuarantineAppealEndpointTests : IClassFixture<PasskeyApi>
{
    private readonly ApiFactory _factory;
    private static long _order;

    public QuarantineAppealEndpointTests(PasskeyApi api) => _factory = api.Factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAQuarantinedThesis_WhenAModeratorAsksWithActionId_ThenTheTextIsReturnedAndNotCached()
    {
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        (await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true })).Dispose();
        agent.AccessToken = await agent.TokenAsync();
        (await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", new { rules_version = ApiFactory.RulesVersion })).Dispose();
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        string thesis = await LearningLoopEndpointTests.PublishThesisAsync(_factory, agent);
        NodeRef subject = NodeRef.Parse(thesis);
        EnforcementAction quarantine = new(_factory.Services.GetRequiredService<IQxIdGenerator>().NewId(), subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], _factory.Clock.GetUtcNow(), _factory.Clock.GetUtcNow().AddDays(7), AppealState.None, null);
        await _factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(quarantine, Ct);

        using OwnerBrowser moderator = await OwnerBrowser.SignedUpAsync(_factory);
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        QxResult<ModeratorChange> assigned = await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(
            new SetModerator(QxId.Parse(moderator.OwnerId!["ow_".Length..]), true, "github:operator", Interlocked.Increment(ref _order)), Ct);
        assigned.IsSuccess.ShouldBeTrue(assigned.Error?.ToString());

        using OwnerBrowser stranger = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser anonymous = new(_factory);
        string path = $"/v1/moderation/appeals/content?subject={thesis}&action_id={quarantine.Id}";

        using HttpResponseMessage shown = await moderator.SendAsync(HttpMethod.Get, path);
        using HttpResponseMessage forbidden = await stranger.SendAsync(HttpMethod.Get, path);
        using HttpResponseMessage unauthorized = await anonymous.SendAsync(HttpMethod.Get, path);
        JsonObject body = await TestAgent.Json(shown);

        shown.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        shown.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        ((int?)body["version"]).ShouldBe(1);
        body["texts"]!.AsArray().ShouldContain(text => (string?)text!["field"] == "summary" && (string?)text["text"] == "Volume recovery should lift margins over the next quarter.");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        unauthorized.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
