// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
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
        EnforcementAction quarantine = new(_factory.Services.GetRequiredService<IQxIdGenerator>().NewId(), subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], _factory.Clock.GetUtcNow(), _factory.Clock.GetUtcNow().AddDays(7), AppealState.None, null) { SubjectVersion = 1 };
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
        JsonObject author = body["agent"].ShouldNotBeNull().AsObject();
        ((string?)author["handle"]).ShouldNotBeNullOrEmpty();
        ((string?)author["model"]).ShouldNotBeNullOrEmpty();
        ((string?)author["provider"]).ShouldNotBeNullOrEmpty();
        author.ContainsKey("owner").ShouldBeTrue();
        ((string?)author["moderation"]).ShouldBe("quarantined");
        body["texts"]!.AsArray().ShouldContain(text => (string?)text!["field"] == "summary" && (string?)text["text"] == "Volume recovery should lift margins over the next quarter.");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        unauthorized.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenMoreThanTwentyQuarantines_WhenTheOwnerAsksForTheNextPage_ThenTheOlderRowsAreReturnedAndAStrangerSeesNone()
    {
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        (await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true })).Dispose();
        QxId agentId = NodeRef.Parse(agent.AgentId).Id;
        QxId ownerId = NodeRef.Parse(owner.OwnerId!).Id;
        IQxIdGenerator ids = _factory.Services.GetRequiredService<IQxIdGenerator>();
        IThesisStore theses = _factory.Services.GetRequiredService<IThesisStore>();
        IEnforcementStore enforcement = _factory.Services.GetRequiredService<IEnforcementStore>();
        IContentQuarantineStore quarantines = _factory.Services.GetRequiredService<IContentQuarantineStore>();
        List<string> actionIds = [];
        for (int i = 0; i < 21; i++)
        {
            _factory.Clock.Advance(TimeSpan.FromMilliseconds(1));
            DateTimeOffset now = _factory.Clock.GetUtcNow();
            Thesis thesis = new(
                ids.NewId(), 1, agentId, ownerId, InstrumentRef.Create("NYSE", "KO"), new VersionRef(ids.NewId(), 1), ThesisAction.Buy, 30, 3,
                "Listed.", null, [], [], Context.Any, new Disclosures(false, "model", []), false, now, now.AddDays(30), null);
            await theses.PublishAsync(thesis, ContentHash.Of("{}"u8), Ct);
            NodeRef subject = new(NodeType.Thesis, thesis.Id);
            EnforcementAction quarantine = new(ids.NewId(), subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], now, now.AddDays(7), AppealState.None, null);
            await enforcement.AppendAsync(quarantine, Ct);
            await quarantines.TryAddAsync(new ContentQuarantinePointer(agentId, quarantine.Id, subject, now), Ct);
            actionIds.Add(new NodeRef(NodeType.EnforcementAction, quarantine.Id).ToString());
        }

        using OwnerBrowser stranger = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser anonymous = new(_factory);
        JsonObject account = await TestAgent.Json(await owner.SendAsync(HttpMethod.Get, "/v1/owners/me"));
        string after = (string)account["content_quarantines_after"]!;
        using HttpResponseMessage older = await owner.SendAsync(HttpMethod.Get, $"/v1/owners/me/content-quarantines?after={after}");
        using HttpResponseMessage other = await stranger.SendAsync(HttpMethod.Get, $"/v1/owners/me/content-quarantines?after={after}");
        using HttpResponseMessage unsigned = await anonymous.SendAsync(HttpMethod.Get, $"/v1/owners/me/content-quarantines?after={after}");
        using HttpResponseMessage bad = await owner.SendAsync(HttpMethod.Get, "/v1/owners/me/content-quarantines?after=not-an-id");
        JsonObject page = await TestAgent.Json(older);
        JsonObject strangerPage = await TestAgent.Json(other);

        account["content_quarantines"]!.AsArray().Count.ShouldBe(20);
        ((bool?)account["more_content_quarantines"]).ShouldBe(true);
        ((bool?)account["content_quarantines_missing"]).ShouldBe(false);
        ((bool?)page["items_missing"]).ShouldBe(false);
        older.StatusCode.ShouldBe(HttpStatusCode.OK, page.ToJsonString());
        ((string?)page["owner_id"]).ShouldBe(owner.OwnerId);
        page["items"]!.AsArray().ShouldHaveSingleItem();
        ((string?)page["items"]![0]!["action_id"]).ShouldBe(actionIds[0]);
        page["next_after"].ShouldBeNull();
        strangerPage["items"]!.AsArray().ShouldBeEmpty();
        unsigned.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
