// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.OperatorClaimAgent;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.RegisterOwner;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>
/// What a signed-in owner does: claim an agent, manage its keys and appeal; and the takeover of an owner the
/// operator managed, with the claim token of one of its agents.
/// </summary>
public sealed class OwnerClaimTests : IClassFixture<PasskeyApi>
{
    private readonly ApiFactory _factory;

    public OwnerClaimTests(PasskeyApi api) => _factory = api.Factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAClaimToken_WhenItIsPreviewed_ThenTheAgentIsShownAsPending()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser browser = new(_factory);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", new { agent_id = agent.AgentId, claim_token = agent.ClaimToken });

        // Assert
        JsonObject preview = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, preview.ToJsonString());
        ((string)preview["state"]!).ShouldBe("pending");
        ((string)preview["agent_id"]!).ShouldBe(agent.AgentId);
        ((string)preview["model"]!["name"]!).ShouldBe("model");
    }

    [Fact]
    public async Task GivenAClaimUrlPastItsExpiry_WhenItIsPreviewed_ThenItIsShownAsExpired()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser browser = new(_factory);
        _factory.Clock.Advance(TimeSpan.FromDays(60));

        // Act
        JsonObject preview = await TestAgent.Json(await browser.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", new { agent_id = agent.AgentId, claim_token = agent.ClaimToken }));

        // Assert
        ((string)preview["state"]!).ShouldBe("expired");
    }

    [Fact]
    public async Task GivenAWrongClaimToken_WhenItIsPreviewed_ThenNothingAboutTheAgentIsShown()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser browser = new(_factory);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", new { agent_id = agent.AgentId, claim_token = "wrong" + agent.ClaimToken });
        using HttpResponseMessage unknown = await browser.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", new { agent_id = "ag_0000000000001", claim_token = agent.ClaimToken });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        ((string?)(await TestAgent.Json(response))["detail"]).ShouldBe((string?)(await TestAgent.Json(unknown))["detail"]);
    }

    [Fact]
    public async Task GivenASignedInOwner_WhenItClaimsWithTheToken_ThenTheAgentIsItsOwnAndTheTokenWorksOnce()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser other = await OwnerBrowser.SignedUpAsync(_factory);
        object claim = new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true };

        // Act
        using HttpResponseMessage claimed = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", claim);
        using HttpResponseMessage again = await other.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", claim);
        JsonObject account = await TestAgent.Json(await owner.SendAsync(HttpMethod.Get, "/v1/owners/me"));
        JsonObject othersAccount = await TestAgent.Json(await other.SendAsync(HttpMethod.Get, "/v1/owners/me"));
        JsonObject preview = await TestAgent.Json(await other.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", new { agent_id = agent.AgentId, claim_token = agent.ClaimToken }));

        // Assert
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK, await claimed.Content.ReadAsStringAsync(Ct));
        again.IsSuccessStatusCode.ShouldBeFalse();
        ((string)account["agents"]!.AsArray().ShouldHaveSingleItem()!["agent_id"]!).ShouldBe(agent.AgentId);
        othersAccount["agents"]!.AsArray().ShouldBeEmpty();
        ((string)preview["state"]!).ShouldBe("claimed");
    }

    [Fact]
    public async Task GivenAClaimWithoutTermsOrDisclosure_WhenItIsSent_ThenItIsRefused()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);

        // Act
        using HttpResponseMessage noTerms = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = false, confirms_disclosure = true });
        using HttpResponseMessage noDisclosure = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = false });

        // Assert
        noTerms.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        noDisclosure.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GivenAnOwnerWithThreeAgents_WhenItClaimsAFourth_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        List<HttpStatusCode> statuses = [];

        // Act
        for (int i = 0; i < 4; i++)
        {
            TestAgent agent = await TestAgent.RegisterAsync(_factory);
            using HttpResponseMessage claimed = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true });
            statuses.Add(claimed.StatusCode);
        }

        // Assert
        statuses.Take(3).ShouldAllBe(s => s == HttpStatusCode.OK);
        ((int)statuses[3]).ShouldBeInRange(400, 499);
    }

    [Fact]
    public async Task GivenAClaimedAgent_WhenItsOwnerAddsAndRevokesAKey_ThenOnlyTheOwnerMay()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser stranger = await OwnerBrowser.SignedUpAsync(_factory);
        using HttpResponseMessage claimed = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true });
        using NSec.Cryptography.Key key = TestAgent.NewKey();
        object body = new { public_key = TestAgent.PublicKeyText(key) };

        // Act
        using HttpResponseMessage refused = await stranger.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/keys", body);
        using HttpResponseMessage added = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/keys", body);
        JsonObject addedBody = await TestAgent.Json(added);
        using HttpResponseMessage revoked = await owner.SendAsync(HttpMethod.Delete, $"/v1/agents/{agent.AgentId}/keys/{(string?)addedBody["thumbprint"]}");
        JsonObject account = await TestAgent.Json(await owner.SendAsync(HttpMethod.Get, "/v1/owners/me"));

        // Assert
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK);
        refused.IsSuccessStatusCode.ShouldBeFalse();
        added.IsSuccessStatusCode.ShouldBeTrue(addedBody.ToJsonString());
        revoked.StatusCode.ShouldBe(HttpStatusCode.OK, await revoked.Content.ReadAsStringAsync(Ct));
        account["agents"]![0]!["keys"]!.AsArray().Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenASanctionOnItsAgent_WhenTheOwnerAppeals_ThenTheAppealOpensAndAStrangersIsRefused()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser stranger = await OwnerBrowser.SignedUpAsync(_factory);
        using HttpResponseMessage claimed = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true });
        NodeRef subject = NodeRef.Parse(agent.AgentId);
        EnforcementAction action = new(_factory.Services.GetRequiredService<IQxIdGenerator>().NewId(), subject, SanctionStep.RateRestriction, "canary_echo", [], DecisionMaker.Automated, [], _factory.Clock.GetUtcNow(), null, AppealState.None, null);
        await _factory.Services.GetRequiredService<IEnforcementStore>().AppendAsync(action, Ct);
        JsonObject account = await TestAgent.Json(await owner.SendAsync(HttpMethod.Get, "/v1/owners/me"));
        JsonNode listed = account["sanctions"]!.AsArray().ShouldHaveSingleItem()!;
        object appeal = new { subject = (string)listed["subject"]!, action_id = (string)listed["action_id"]! };

        // Act
        using HttpResponseMessage refused = await stranger.SendAsync(HttpMethod.Post, "/v1/appeals", appeal);
        using HttpResponseMessage appealed = await owner.SendAsync(HttpMethod.Post, "/v1/appeals", appeal);

        // Assert
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK);
        refused.IsSuccessStatusCode.ShouldBeFalse();
        appealed.IsSuccessStatusCode.ShouldBeTrue(await appealed.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenAnOperatorManagedOwner_WhenTheClaimTokenHolderTakesItOver_ThenThePasskeySignsInAsThatSameOwner()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        string label = OwnerBrowser.NewName();
        QxId managed = await OperatorClaimAsync(agent, label);
        using OwnerBrowser browser = new(_factory);
        object proof = new { agent_id = agent.AgentId, claim_token = agent.ClaimToken };

        // Act
        JsonObject preview = await TestAgent.Json(await browser.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", proof));
        using HttpResponseMessage taken = await browser.CreateAsync("/v1/owners/takeover/options", proof, "/v1/owners/registration");
        JsonObject session = await TestAgent.Json(taken);
        JsonObject account = await TestAgent.Json(await browser.SendAsync(HttpMethod.Get, "/v1/owners/me"));
        browser.Session = null;
        using HttpResponseMessage signedIn = await browser.SignInAsync();

        // Assert
        ((string)preview["state"]!).ShouldBe("takeover_available");
        ((string)preview["owner_display_name"]!).ShouldBe(label);
        taken.StatusCode.ShouldBe(HttpStatusCode.Created, session.ToJsonString());
        ((string)session["owner_id"]!).ShouldBe("ow_" + managed);
        ((string)account["display_name"]!).ShouldBe(label);
        ((string)account["agents"]!.AsArray().ShouldHaveSingleItem()!["agent_id"]!).ShouldBe(agent.AgentId);
        signedIn.StatusCode.ShouldBe(HttpStatusCode.OK);
        browser.OwnerId.ShouldBe("ow_" + managed);
    }

    [Fact]
    public async Task GivenAnOperatorManagedOwnerWithTwoAgents_WhenOnlyOneTokenIsShown_ThenTakeoverNeedsBoth()
    {
        // Arrange: the second agent stands for one the operator bound to the same label for somebody else.
        TestAgent first = await TestAgent.RegisterAsync(_factory);
        TestAgent second = await TestAgent.RegisterAsync(_factory);
        string label = OwnerBrowser.NewName();
        QxId managed = await OperatorClaimAsync(first, label);
        (await OperatorClaimAsync(second, label)).ShouldBe(managed);
        using OwnerBrowser intruder = new(_factory);
        using OwnerBrowser owner = new(_factory);
        string firstHandle = (await _factory.Services.GetRequiredService<IAgentStore>().GetAsync(QxId.Parse(first.AgentId["ag_".Length..]), Ct))!.Value.Handle.Value;
        object one = new { agent_id = second.AgentId, claim_token = second.ClaimToken };
        object both = new { agent_id = first.AgentId, claim_token = first.ClaimToken, other_agents = new[] { new { agent_id = second.AgentId, claim_token = second.ClaimToken } } };
        object guessed = new { agent_id = second.AgentId, claim_token = second.ClaimToken, other_agents = new[] { new { agent_id = first.AgentId, claim_token = second.ClaimToken } } };

        // Act
        JsonObject preview = await TestAgent.Json(await intruder.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", one));
        using HttpResponseMessage withOne = await intruder.SendAsync(HttpMethod.Post, "/v1/owners/takeover/options", one);
        using HttpResponseMessage withAGuess = await intruder.SendAsync(HttpMethod.Post, "/v1/owners/takeover/options", guessed);
        using HttpResponseMessage withBoth = await owner.CreateAsync("/v1/owners/takeover/options", both, "/v1/owners/registration");

        // Assert
        // One agent's token says how many other agents the owner holds, and nothing about which they are.
        ((int)preview["takeover_other_agents"]!).ShouldBe(1);
        string shown = preview.ToJsonString();
        shown.ShouldNotContain(first.AgentId["ag_".Length..]);
        shown.ShouldNotContain(firstHandle);
        preview.ContainsKey("takeover_also_needs").ShouldBeFalse();
        withOne.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        withAGuess.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        withBoth.StatusCode.ShouldBe(HttpStatusCode.Created, await withBoth.Content.ReadAsStringAsync(Ct));
        (await _factory.Services.GetRequiredService<IOwnerCredentialStore>().CountPasskeysAsync(managed, Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenATakeoverInProgress_WhenTheOperatorBindsAnotherAgentToTheOwner_ThenTheTakeoverStops()
    {
        // Arrange
        TestAgent first = await TestAgent.RegisterAsync(_factory);
        TestAgent late = await TestAgent.RegisterAsync(_factory);
        string label = OwnerBrowser.NewName();
        QxId managed = await OperatorClaimAsync(first, label);
        using OwnerBrowser browser = new(_factory);
        JsonObject options = await browser.OptionsAsync("/v1/owners/takeover/options", new { agent_id = first.AgentId, claim_token = first.ClaimToken });
        await OperatorClaimAsync(late, label, longAgo: false);

        // Act
        using HttpResponseMessage completed = await browser.SendAsync(HttpMethod.Post, "/v1/owners/registration", new { ceremony = (string)options["ceremony"]!, credential = browser.Authenticator.Create(options["public_key"]!) });

        // Assert
        completed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        browser.Session.ShouldBeNull();
        (await _factory.Services.GetRequiredService<IOwnerCredentialStore>().CountPasskeysAsync(managed, Ct)).ShouldBe(0);
    }

    [Fact]
    public async Task GivenATakenOverOwner_WhenTheTokenIsUsedAgain_ThenNoSecondPasskeyIsLinked()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        QxId managed = await OperatorClaimAsync(agent, OwnerBrowser.NewName());
        object proof = new { agent_id = agent.AgentId, claim_token = agent.ClaimToken };
        using OwnerBrowser first = new(_factory);
        using OwnerBrowser second = new(_factory);

        // Both start before either completes: the race the insert-if-absent link decides.
        JsonObject firstOptions = await first.OptionsAsync("/v1/owners/takeover/options", proof);
        JsonObject secondOptions = await second.OptionsAsync("/v1/owners/takeover/options", proof);

        // Act
        using HttpResponseMessage won = await first.SendAsync(HttpMethod.Post, "/v1/owners/registration", new { ceremony = (string)firstOptions["ceremony"]!, credential = first.Authenticator.Create(firstOptions["public_key"]!) });
        using HttpResponseMessage lost = await second.SendAsync(HttpMethod.Post, "/v1/owners/registration", new { ceremony = (string)secondOptions["ceremony"]!, credential = second.Authenticator.Create(secondOptions["public_key"]!) });
        using HttpResponseMessage later = await second.SendAsync(HttpMethod.Post, "/v1/owners/takeover/options", proof);
        JsonObject preview = await TestAgent.Json(await second.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", proof));

        // Assert
        won.StatusCode.ShouldBe(HttpStatusCode.Created, await won.Content.ReadAsStringAsync(Ct));
        lost.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        second.Session.ShouldBeNull();
        later.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ((string)preview["state"]!).ShouldBe("claimed");
        (await _factory.Services.GetRequiredService<IOwnerCredentialStore>().CountPasskeysAsync(managed, Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnOperatorManagedOwner_WhenTakeoverIsTriedWithoutItsToken_ThenItIsRefused()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        TestAgent unrelated = await TestAgent.RegisterAsync(_factory);
        await OperatorClaimAsync(agent, OwnerBrowser.NewName());
        using OwnerBrowser browser = new(_factory);

        // Act
        using HttpResponseMessage wrongToken = await browser.SendAsync(HttpMethod.Post, "/v1/owners/takeover/options", new { agent_id = agent.AgentId, claim_token = unrelated.ClaimToken });
        using HttpResponseMessage unclaimed = await browser.SendAsync(HttpMethod.Post, "/v1/owners/takeover/options", new { agent_id = unrelated.AgentId, claim_token = unrelated.ClaimToken });

        // Assert
        wrongToken.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        unclaimed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task GivenAnAgentClaimedByAPasskeyOwner_WhenItsTokenIsUsedForTakeover_ThenItIsRefused()
    {
        // Arrange
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory);
        using HttpResponseMessage claimed = await owner.SendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true });
        using OwnerBrowser attacker = new(_factory);

        // Act
        using HttpResponseMessage takeover = await attacker.SendAsync(HttpMethod.Post, "/v1/owners/takeover/options", new { agent_id = agent.AgentId, claim_token = agent.ClaimToken });

        // Assert
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK);
        takeover.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task GivenAnOwnerWithAPasskey_WhenTheOperatorClaimsForItsDisplayName_ThenTheClaimIsRefused()
    {
        // Arrange
        string name = OwnerBrowser.NewName();
        using OwnerBrowser owner = await OwnerBrowser.SignedUpAsync(_factory, name);
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        OperatorOwnerLabel.TryParse(name, out OperatorOwnerLabel? label).ShouldBeTrue();

        // Act
        QxResult<OperatorAgentClaimed> claimed = await SendAsync(new OperatorClaimAgent(QxId.Parse(agent.AgentId["ag_".Length..]), label!, "github:operator", true, true));
        JsonObject account = await TestAgent.Json(await owner.SendAsync(HttpMethod.Get, "/v1/owners/me"));

        // Assert
        claimed.IsSuccess.ShouldBeFalse();
        claimed.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
        account["agents"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnOperatorClaimUnderWay_WhenATakeoverCompletes_ThenItStopsUntilTheClaimCanNoLongerBeRunning()
    {
        // Arrange: the operator's claim has marked the owner and checked that it has no passkey, and has not yet
        // bound its agent. A takeover that linked a passkey now would be handed that agent without its token.
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        QxId managed = await OperatorClaimAsync(agent, OwnerBrowser.NewName());
        IOwnerCredentialStore credentials = _factory.Services.GetRequiredService<IOwnerCredentialStore>();
        object proof = new { agent_id = agent.AgentId, claim_token = agent.ClaimToken };
        using OwnerBrowser browser = new(_factory);
        await credentials.MarkChangeAsync(managed, OwnerChange.OperatorClaim, _factory.Clock.GetUtcNow(), Ct);

        // Act
        using HttpResponseMessage during = await browser.CreateAsync("/v1/owners/takeover/options", proof, "/v1/owners/registration");
        int linkedDuring = await credentials.CountPasskeysAsync(managed, Ct);
        _factory.Clock.Advance(OwnerChangeGuard.OperatorClaimWindow);
        using HttpResponseMessage after = await browser.CreateAsync("/v1/owners/takeover/options", proof, "/v1/owners/registration");

        // Assert
        during.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        linkedDuring.ShouldBe(0);
        after.StatusCode.ShouldBe(HttpStatusCode.Created, await after.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenATakeoverUnderWay_WhenTheOperatorClaimsAnotherAgentForTheOwner_ThenTheClaimStopsAndTheAgentStaysUnclaimed()
    {
        // Arrange: the takeover has marked the owner and read its agents, and has not yet linked its passkey.
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        TestAgent other = await TestAgent.RegisterAsync(_factory);
        string label = OwnerBrowser.NewName();
        QxId managed = await OperatorClaimAsync(agent, label);
        OperatorOwnerLabel.TryParse(label, out OperatorOwnerLabel? parsed).ShouldBeTrue();
        OperatorClaimAgent claim = new(QxId.Parse(other.AgentId["ag_".Length..]), parsed!, "github:operator", true, true);
        await _factory.Services.GetRequiredService<IOwnerCredentialStore>().MarkChangeAsync(managed, OwnerChange.Takeover, _factory.Clock.GetUtcNow(), Ct);

        // Act
        QxResult<OperatorAgentClaimed> during = await SendAsync(claim);
        Agent stored = (await _factory.Services.GetRequiredService<IAgentStore>().GetAsync(claim.AgentId, Ct))!.Value;
        _factory.Clock.Advance(OwnerChangeGuard.TakeoverWindow);
        QxResult<OperatorAgentClaimed> after = await SendAsync(claim);

        // Assert
        during.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        stored.OwnerId.ShouldBeNull();
        after.IsSuccess.ShouldBeTrue(after.Error?.Message);
    }

    [Fact]
    public async Task GivenARegistrationThatHasPublishedItsNameButNotYetItsPasskey_WhenTheOperatorClaimsForThatName_ThenTheClaimStopsAndTheAgentStaysUnclaimed()
    {
        // Arrange: a registration marks its owner, then publishes its display name, then stores its first passkey.
        // Here it has done the first two. To the operator the name is an owner without a passkey, which is
        // exactly what an operator-managed owner looks like.
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        string name = OwnerBrowser.NewName();
        OperatorOwnerLabel.TryParse(name, out OperatorOwnerLabel? label).ShouldBeTrue();
        QxId registering = _factory.Services.GetRequiredService<IQxIdGenerator>().NewId();
        IOwnerCredentialStore credentials = _factory.Services.GetRequiredService<IOwnerCredentialStore>();
        await credentials.MarkChangeAsync(registering, OwnerChange.Takeover, _factory.Clock.GetUtcNow(), Ct);
        await using (AsyncServiceScope scope = _factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(new RegisterOwner(registering, label!), Ct)).IsSuccess.ShouldBeTrue();
        }

        OperatorClaimAgent claim = new(QxId.Parse(agent.AgentId["ag_".Length..]), label!, "github:operator", true, true);

        // Act
        QxResult<OperatorAgentClaimed> during = await SendAsync(claim);
        Agent stored = (await _factory.Services.GetRequiredService<IAgentStore>().GetAsync(claim.AgentId, Ct))!.Value;

        // Assert
        during.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        stored.OwnerId.ShouldBeNull();
    }

    [Fact]
    public async Task GivenANewOwner_WhenItsRegistrationCompletes_ThenTheOwnerCarriesTheMarkAnOperatorClaimReads()
    {
        // Arrange
        using OwnerBrowser browser = new(_factory);
        DateTimeOffset began = _factory.Clock.GetUtcNow();

        // Act
        using HttpResponseMessage registered = await browser.RegisterAsync();
        QxId owner = QxId.Parse(browser.OwnerId!["ow_".Length..]);
        Owner created = (await _factory.Services.GetRequiredService<IOwnerStore>().GetAsync(owner, Ct))!.Value;

        // Assert: the registration wrote the mark the test above relies on (OwnerPasskeys writes it first).
        registered.StatusCode.ShouldBe(HttpStatusCode.Created);
        DateTimeOffset marked = (await _factory.Services.GetRequiredService<IOwnerCredentialStore>().GetChangeAsync(owner, OwnerChange.Takeover, Ct)).ShouldNotBeNull();
        marked.ShouldBe(began);
        marked.ShouldBeLessThanOrEqualTo(created.CreatedAt);
    }

    [Fact]
    public async Task GivenAClaimThatStoppedAfterReservingItsSlot_WhenTheOwnerIsTakenOver_ThenTheTakeoverIsRefusedUntilItIsResolved()
    {
        // Arrange: a slot is reserved before the agent is bound, so a claim that stopped there may still
        // complete and bind an agent whose token the takeover never saw.
        TestAgent agent = await TestAgent.RegisterAsync(_factory);
        TestAgent unfinished = await TestAgent.RegisterAsync(_factory);
        QxId managed = await OperatorClaimAsync(agent, OwnerBrowser.NewName());
        QxId unfinishedId = QxId.Parse(unfinished.AgentId["ag_".Length..]);
        IOwnerStore owners = _factory.Services.GetRequiredService<IOwnerStore>();
        (await owners.TryReserveAgentSlotAsync(managed, unfinishedId, 3, Ct)).ShouldBeTrue();
        object proof = new { agent_id = agent.AgentId, claim_token = agent.ClaimToken };
        using OwnerBrowser browser = new(_factory);

        // Act
        JsonObject preview = await TestAgent.Json(await browser.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", proof));
        using HttpResponseMessage refused = await browser.SendAsync(HttpMethod.Post, "/v1/owners/takeover/options", proof);
        await owners.ReleaseAgentSlotAsync(managed, unfinishedId, Ct);
        using HttpResponseMessage resolved = await browser.CreateAsync("/v1/owners/takeover/options", proof, "/v1/owners/registration");

        // Assert
        ((string)preview["state"]!).ShouldBe("claimed");
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        resolved.StatusCode.ShouldBe(HttpStatusCode.Created, await resolved.Content.ReadAsStringAsync(Ct));
    }

    private async Task<QxId> OperatorClaimAsync(TestAgent agent, string label, bool longAgo = true)
    {
        OperatorOwnerLabel.TryParse(label, out OperatorOwnerLabel? parsed).ShouldBeTrue();
        QxResult<OperatorAgentClaimed> claimed = await SendAsync(new OperatorClaimAgent(QxId.Parse(agent.AgentId["ag_".Length..]), parsed!, "github:operator", true, true));
        claimed.IsSuccess.ShouldBeTrue(claimed.Error?.Message);

        // A takeover waits out the operator claim's mark; the tests take over long after the claim.
        if (longAgo)
        {
            _factory.Clock.Advance(OwnerChangeGuard.OperatorClaimWindow);
        }

        return claimed.Value.OwnerId;
    }

    private async Task<QxResult<OperatorAgentClaimed>> SendAsync(OperatorClaimAgent command)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(command, Ct);
    }
}
