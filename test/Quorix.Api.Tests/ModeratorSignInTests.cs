// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Features.OperatorClaimAgent;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>
/// Moderator sign-in: a moderator is a signed-in owner whose account an operator gave the role. Covers who gets
/// in, that revoking and signing out take effect at once, and that no request can grant the role.
/// </summary>
public sealed class ModeratorSignInTests : IClassFixture<PasskeyApi>
{
    private const string Sanctions = "/v1/moderation/network-sanctions";

    private readonly ApiFactory _factory;

    public ModeratorSignInTests(PasskeyApi api) => _factory = api.Factory;

    // Each request the operator makes is later than the one before, as the workflow numbers its runs.
    private static long _order;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenNoSession_WhenAModeratorEndpointIsCalled_ThenItIsUnauthorizedAndNotCached()
    {
        // Arrange
        using OwnerBrowser browser = new(_factory);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(HttpMethod.Get, Sanctions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenASignedInOwnerWithoutTheRole_WhenModeratorEndpointsAreCalled_ThenEachIsForbidden()
    {
        // Arrange
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);

        // Act
        using HttpResponseMessage list = await owner.SendAsync(HttpMethod.Get, Sanctions);
        using HttpResponseMessage apply = await owner.SendAsync(HttpMethod.Post, Sanctions, new { network = "198.51.100.0/24", action = "block", reason_code = "abuse", duration_minutes = 60 });
        using HttpResponseMessage lift = await owner.SendAsync(HttpMethod.Post, Sanctions + "/01J9Z3K4M5N6P/lift", new { reason_code = "mistake" });
        using HttpResponseMessage decide = await owner.SendAsync(HttpMethod.Post, "/v1/moderation/appeals/decision", new { subject = "ag_01J9Z3K4M5N6P", action_id = "01J9Z3K4M5N6P", overturn = true });
        JsonObject account = await TestAgent.Json(await owner.SendAsync(HttpMethod.Get, "/v1/owners/me"));

        // Assert
        new[] { list.StatusCode, apply.StatusCode, lift.StatusCode, decide.StatusCode }.ShouldAllBe(s => s == HttpStatusCode.Forbidden);
        ((bool)account["is_moderator"]!).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAnOwnerTheOperatorMadeAModerator_WhenTheyBlockAndLiftANetwork_ThenBothWorkUnderTheirOwnerId()
    {
        // Arrange
        using OwnerBrowser moderator = await ModeratorAsync();

        // Act
        using HttpResponseMessage applied = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { network = "198.51.100.0/24", action = "block", reason_code = "abuse", duration_minutes = 60 });
        JsonObject sanction = await TestAgent.Json(applied);
        using HttpResponseMessage list = await moderator.SendAsync(HttpMethod.Get, Sanctions);
        string listed = await list.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage lifted = await moderator.SendAsync(HttpMethod.Post, $"{Sanctions}/{(string?)sanction["id"]}/lift", new { reason_code = "mistake" });
        JsonObject account = await TestAgent.Json(await moderator.SendAsync(HttpMethod.Get, "/v1/owners/me"));

        // Assert
        applied.IsSuccessStatusCode.ShouldBeTrue(sanction.ToJsonString());
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        listed.ShouldContain((string)sanction["id"]!);
        lifted.IsSuccessStatusCode.ShouldBeTrue(await lifted.Content.ReadAsStringAsync(Ct));
        ((bool)account["is_moderator"]!).ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.example")]
    public async Task GivenAModeratorsCookie_WhenTheRequestIsNotFromTheSite_ThenItIsRefused(string? origin)
    {
        // Arrange
        using OwnerBrowser moderator = await ModeratorAsync();
        moderator.Origin = origin;

        // Act
        using HttpResponseMessage response = await moderator.SendAsync(HttpMethod.Post, Sanctions, new { network = "198.51.100.0/24", action = "block", reason_code = "abuse", duration_minutes = 60 });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenAModerator_WhenTheRoleIsRevokedOrTheySignOut_ThenTheNextRequestIsRefused()
    {
        // Arrange
        using OwnerBrowser revoked = await ModeratorAsync();
        using OwnerBrowser signedOut = await ModeratorAsync();
        string oldSession = signedOut.Session!;

        // Act
        (await SetAsync(revoked, moderator: false)).IsSuccess.ShouldBeTrue();
        using HttpResponseMessage afterRevoke = await revoked.SendAsync(HttpMethod.Get, Sanctions);
        (await signedOut.SendAsync(HttpMethod.Delete, "/v1/owners/session")).Dispose();
        signedOut.Session = oldSession;
        using HttpResponseMessage afterSignOut = await signedOut.SendAsync(HttpMethod.Get, Sanctions);

        // Assert
        afterRevoke.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        afterSignOut.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(SanctionStep.OwnerBan, 24)]
    [InlineData(SanctionStep.Suspension, 72)]
    public async Task GivenAModerator_WhenTheirOwnerAccountIsBannedOrSuspended_ThenModeratorCallsAreRefusedUntilTheSanctionEnds(SanctionStep step, int hours)
    {
        // Arrange
        using OwnerBrowser banned = await ModeratorAsync();
        using OwnerBrowser other = await ModeratorAsync();
        DateTimeOffset now = _factory.Clock.GetUtcNow();
        EnforcementAction ban = new(QxId.Create(now, 2, Random.Shared.Next(4096)), new NodeRef(NodeType.Owner, Id(banned)), step, "abuse.test", [], DecisionMaker.Human, [], now.AddSeconds(-1), now.AddHours(hours), AppealState.None, null);
        using HttpResponseMessage before = await banned.SendAsync(HttpMethod.Get, Sanctions);

        // Act
        (await _factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(ban, Ct)).ShouldBe(WriteOutcome.Created);
        using HttpResponseMessage read = await banned.SendAsync(HttpMethod.Get, Sanctions);
        using HttpResponseMessage write = await banned.SendAsync(HttpMethod.Post, Sanctions, new { network = "203.0.113.0/24", action = "block", reason_code = "abuse.test", duration_minutes = 60 });
        JsonObject account = await TestAgent.Json(await banned.SendAsync(HttpMethod.Get, "/v1/owners/me"));
        using HttpResponseMessage unaffected = await other.SendAsync(HttpMethod.Get, Sanctions);
        _factory.Clock.Advance(TimeSpan.FromHours(hours + 1));
        (await banned.SignInAsync()).StatusCode.ShouldBe(HttpStatusCode.OK);
        using HttpResponseMessage afterTheBan = await banned.SendAsync(HttpMethod.Get, Sanctions);

        // Assert
        before.StatusCode.ShouldBe(HttpStatusCode.OK);
        read.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        write.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        ((bool)account["is_moderator"]!).ShouldBeFalse("the account page offers moderation only to someone who can use it");
        (await _factory.Services.GetRequiredService<IModeratorStore>().GetAsync(Id(banned), Ct)).ShouldNotBeNull("the role row is the operator's to remove");
        unaffected.StatusCode.ShouldBe(HttpStatusCode.OK);
        afterTheBan.StatusCode.ShouldBe(HttpStatusCode.OK, "the sanction ended; the operator did not revoke the role");
    }

    [Fact]
    public async Task GivenAnOwner_WhenTheyAskForTheRoleInEveryRequestTheyCanMake_ThenNothingGrantsIt()
    {
        // Arrange
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        owner.Client.DefaultRequestHeaders.Add(ApiFactory.ModeratorHeader, owner.OwnerId!["ow_".Length..]);
        owner.Client.DefaultRequestHeaders.Add("X-Moderator", "true");

        // Act
        using HttpResponseMessage email = await owner.SendAsync(HttpMethod.Put, "/v1/owners/me/email", new { email = "someone@example.com", is_moderator = true, role = "moderator" });
        using HttpResponseMessage put = await owner.SendAsync(HttpMethod.Put, "/v1/owners/me", new { is_moderator = true });
        using HttpResponseMessage post = await owner.SendAsync(HttpMethod.Post, "/v1/moderation/moderators", new { owner_id = owner.OwnerId });
        using HttpResponseMessage list = await owner.SendAsync(HttpMethod.Get, Sanctions);

        // Assert
        put.IsSuccessStatusCode.ShouldBeFalse();
        post.IsSuccessStatusCode.ShouldBeFalse();
        list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _factory.Services.GetRequiredService<IModeratorStore>().GetAsync(Id(owner), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnOperatorManagedOwner_WhenTheRoleIsAssignedBeforeTakeover_ThenItIsRefusedSoTheClaimTokenHolderCannotBecomeAModerator()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        OperatorOwnerLabel.TryParse(OwnerBrowser.NewName(), out OperatorOwnerLabel? label).ShouldBeTrue();
        QxResult<OperatorAgentClaimed> claimed = await SendAsync(new OperatorClaimAgent(QxId.Parse(agent.AgentId["ag_".Length..]), label!, "github:operator", true, true));
        using OwnerBrowser browser = new(_factory);

        // A takeover waits out the operator claim's mark.
        _factory.Clock.Advance(OwnerChangeGuard.OperatorClaimWindow);

        // Act
        QxResult<ModeratorChange> assigned = await SendAsync(new SetModerator(claimed.Value.OwnerId, true, "github:operator", 1));
        using HttpResponseMessage taken = await browser.CreateAsync("/v1/owners/takeover/options", new { agent_id = agent.AgentId, claim_token = agent.ClaimToken }, "/v1/owners/registration");
        using HttpResponseMessage list = await browser.SendAsync(HttpMethod.Get, Sanctions);

        // Assert
        assigned.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        taken.StatusCode.ShouldBe(HttpStatusCode.Created);
        list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GivenAnAppealAboutAModeratorsOwnAgent_WhenTheyDecideIt_ThenItIsForbiddenAndAnotherModeratorCanDecide()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser moderator = await ModeratorAsync();
        using OwnerBrowser other = await ModeratorAsync();
        (await moderator.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true })).Dispose();
        EnforcementAction action = new(_factory.Services.GetRequiredService<IQxIdGenerator>().NewId(), NodeRef.Parse(agent.AgentId), SanctionStep.RateRestriction, "canary_echo", [], DecisionMaker.Automated, [], _factory.Clock.GetUtcNow(), null, AppealState.None, null);
        await _factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(action, Ct);
        object decision = new { subject = agent.AgentId, action_id = action.Id.ToString(), overturn = true };
        using HttpResponseMessage appealed = await moderator.SendAsync(HttpMethod.Post, "/v1/appeals", new { subject = agent.AgentId, action_id = action.Id.ToString() });

        // Act
        using HttpResponseMessage own = await moderator.SendAsync(HttpMethod.Post, "/v1/moderation/appeals/decision", decision);
        using HttpResponseMessage others = await other.SendAsync(HttpMethod.Post, "/v1/moderation/appeals/decision", decision);

        // Assert
        appealed.IsSuccessStatusCode.ShouldBeTrue(await appealed.Content.ReadAsStringAsync(Ct));
        own.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        others.IsSuccessStatusCode.ShouldBeTrue(await others.Content.ReadAsStringAsync(Ct));
    }

    private static QxId Id(OwnerBrowser browser) => QxId.Parse(browser.OwnerId!["ow_".Length..]);

    private async Task<OwnerBrowser> ModeratorAsync()
    {
        OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        (await SetAsync(browser, moderator: true)).IsSuccess.ShouldBeTrue();
        return browser;
    }

    // What the workers' moderator job sends; the API has no endpoint for it.
    private Task<QxResult<ModeratorChange>> SetAsync(OwnerBrowser browser, bool moderator) =>
        SendAsync(new SetModerator(Id(browser), moderator, "github:operator", Interlocked.Increment(ref _order)));

    private async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> command)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(command, Ct);
    }
}
