// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>The owner session: its cookie, what a request must carry besides it, how it ends, and what is kept private.</summary>
public sealed class OwnerSessionTests : IClassFixture<PasskeyApi>
{
    private readonly ApiFactory _factory;

    public OwnerSessionTests(PasskeyApi api) => _factory = api.Factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenASignIn_WhenTheCookieIsSet_ThenItIsHostOnlySecureHttpOnlyAndSameSiteStrict()
    {
        // Arrange & Act
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);

        // Assert
        string cookie = browser.LastSetCookie!.ToLowerInvariant();
        cookie.ShouldStartWith("__host-qx_owner=qxos.");
        cookie.ShouldContain("; secure");
        cookie.ShouldContain("; httponly");
        cookie.ShouldContain("; samesite=strict");
        cookie.ShouldContain("; path=/");
        cookie.ShouldNotContain("domain=");
    }

    [Fact]
    public async Task GivenASession_WhenItIsStored_ThenOnlyTheHashOfItsTokenIsKept()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        QxId owner = QxId.Parse(browser.OwnerId!["ow_".Length..]);

        // Act
        IReadOnlyList<OwnerSession> sessions = await _factory.Services.GetRequiredService<IOwnerCredentialStore>().ListSessionsAsync(owner, Ct);

        // Assert
        OwnerSession stored = sessions.ShouldHaveSingleItem();
        browser.Session!.ShouldNotContain(stored.TokenHash.Value);
        (stored.ExpiresAt - stored.IssuedAt).ShouldBe(TimeSpan.FromHours(12));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.example")]
    [InlineData("https://api.test")]
    [InlineData("null")]
    public async Task GivenAValidSessionCookie_WhenTheRequestIsNotFromTheSite_ThenItIsRefused(string? origin)
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Origin = origin;

        // Act
        using HttpResponseMessage read = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage write = await browser.SendAsync(HttpMethod.Put, "/v1/owners/me/email", new { email = "someone@example.com" });

        // Assert
        read.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        write.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.example")]
    public async Task GivenNoSiteOrigin_WhenACeremonyIsStarted_ThenItIsForbidden(string? origin)
    {
        // Arrange
        using OwnerBrowser browser = new(_factory) { Origin = origin };

        // Act
        using HttpResponseMessage options = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session/options", new { });

        // Assert
        options.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GivenTheSecondSiteOrigin_WhenTheOwnerCalls_ThenTheSessionWorksThereToo()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Origin = "https://www.quorix.test";

        // Act
        using HttpResponseMessage read = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        read.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Theory]
    [InlineData("qxos.0000000000000.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("anything")]
    [InlineData("")]
    public async Task GivenACookieTheServerDidNotMint_WhenItIsSent_ThenItIsRefused(string cookie)
    {
        // Arrange
        using OwnerBrowser browser = new(_factory) { Session = cookie };

        // Act
        using HttpResponseMessage read = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        read.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenACookiePlantedBeforeSignIn_WhenTheOwnerSignsIn_ThenTheSessionIsANewValueAndThePlantedOneNeverWorks()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        string owner = browser.OwnerId!["ow_".Length..];
        string planted = $"qxos.{owner}.{new string('B', 43)}";
        browser.Session = planted;

        // Act
        using HttpResponseMessage signedIn = await browser.SignInAsync();
        string minted = browser.Session!;
        browser.Session = planted;
        using HttpResponseMessage read = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.OK);
        minted.ShouldNotBe(planted);
        read.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenASession_WhenTheOwnerSignsOut_ThenTheCookieIsClearedAndTheOldValueStopsWorking()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        string session = browser.Session!;

        // Act
        using HttpResponseMessage signedOut = await browser.SendAsync(HttpMethod.Delete, "/v1/owners/session");
        bool cleared = browser.Session is null;
        browser.Session = session;
        using HttpResponseMessage read = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        signedOut.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        cleared.ShouldBeTrue();
        read.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenTwoSessions_WhenTheOwnerSignsOutEverywhere_ThenBothEnd()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        string first = browser.Session!;
        using HttpResponseMessage again = await browser.SignInAsync();
        string second = browser.Session!;

        // Act
        using HttpResponseMessage ended = await browser.SendAsync(HttpMethod.Delete, "/v1/owners/me/sessions");
        browser.Session = first;
        using HttpResponseMessage withFirst = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        browser.Session = second;
        using HttpResponseMessage withSecond = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        ended.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        withFirst.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        withSecond.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenASessionStartedByAPasskey_WhenThatPasskeyIsRemoved_ThenTheSessionEnds()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser second = new(_factory);
        JsonObject options = await browser.OptionsAsync("/v1/owners/me/passkeys/options");
        using HttpResponseMessage added = await browser.SendAsync(HttpMethod.Post, "/v1/owners/me/passkeys", new { ceremony = (string)options["ceremony"]!, credential = second.Authenticator.Create(options["public_key"]!) });
        using HttpResponseMessage signedIn = await second.SignInAsync();
        string secondHash = ContentHash.Of(second.Authenticator.CredentialId).Value;

        // Act
        using HttpResponseMessage removed = await browser.SendAsync(HttpMethod.Delete, $"/v1/owners/me/passkeys/{secondHash}");
        using HttpResponseMessage withRemoved = await second.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage withKept = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        second.Session = null;
        using HttpResponseMessage signInAgain = await second.SignInAsync();

        // Assert
        removed.StatusCode.ShouldBe(HttpStatusCode.OK, await removed.Content.ReadAsStringAsync(Ct));
        withRemoved.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        withKept.StatusCode.ShouldBe(HttpStatusCode.OK);
        signInAgain.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenAPasskeyRemovedWithoutItsSessionsBeingCleared_WhenAnOldOrALateSessionIsUsed_ThenBothAreRefused()
    {
        // Arrange: the removal's clean-up never ran (the process stopped), and a sign-in that had already
        // verified stored its session afterwards. The passkey row is gone; that alone must end both.
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser second = new(_factory);
        JsonObject options = await browser.OptionsAsync("/v1/owners/me/passkeys/options");
        (await browser.SendAsync(HttpMethod.Post, "/v1/owners/me/passkeys", new { ceremony = (string)options["ceremony"]!, credential = second.Authenticator.Create(options["public_key"]!) })).Dispose();
        (await second.SignInAsync()).Dispose();
        QxId owner = QxId.Parse(browser.OwnerId!["ow_".Length..]);
        ContentHash removedPasskey = ContentHash.Of(second.Authenticator.CredentialId);
        IOwnerCredentialStore store = _factory.Services.GetRequiredService<IOwnerCredentialStore>();
        Guid registration = (await store.GetPasskeyAsync(owner, removedPasskey, Ct))!.Value.Registration;
        string late = "qxos." + owner + "." + new string('A', 43);
        using OwnerBrowser lateBrowser = new(_factory) { Session = late };

        // Act
        (await store.RemovePasskeyAsync(owner, removedPasskey, Ct)).ShouldBe(PasskeyRemoval.Removed);
        await store.AddSessionAsync(new OwnerSession(owner, ContentHash.Of(System.Text.Encoding.ASCII.GetBytes(late)), removedPasskey, _factory.Clock.GetUtcNow(), _factory.Clock.GetUtcNow().AddHours(12), registration, Guid.Empty), Ct);
        using HttpResponseMessage old = await second.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage afterwards = await lateBrowser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage kept = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        (await store.ListSessionsAsync(owner, Ct)).Count.ShouldBe(3, "the session rows are all still stored");
        old.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        afterwards.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        kept.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenASignInVerified_WhenItsPasskeyIsRemovedAndRegisteredAgainBeforeTheSessionIsStored_ThenTheSessionIsNotAccepted()
    {
        // Arrange: the sign-in's assertion was checked against one registration of the credential. Before its
        // session is stored, that registration is removed and the same credential registered again. The session
        // is issued after the new registration, and must still not count: it was never proved against it.
        InterleavedOwnerCredentialStore store = new();
        using ApiFactory factory = new() { OwnersByHeader = false, TestServices = services => services.AddSingleton<IOwnerCredentialStore>(store) };
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(factory);
        using OwnerBrowser second = new(factory);
        JsonObject options = await browser.OptionsAsync("/v1/owners/me/passkeys/options");
        (await browser.SendAsync(HttpMethod.Post, "/v1/owners/me/passkeys", new { ceremony = (string)options["ceremony"]!, credential = second.Authenticator.Create(options["public_key"]!) })).Dispose();
        Guid? reRegistered = null;
        store.BeforeNextSession = async (inner, session) =>
        {
            OwnerPasskey proved = (await inner.GetPasskeyAsync(session.OwnerId, session.CredentialHash, Ct))!.Value;
            (await inner.RemovePasskeyAsync(session.OwnerId, session.CredentialHash, Ct)).ShouldBe(PasskeyRemoval.Removed);
            reRegistered = Guid.NewGuid();
            (await inner.TryAddPasskeyAsync(proved with { Registration = reRegistered.Value, CreatedAt = session.IssuedAt.AddSeconds(-1) }, 10, Ct)).ShouldBe(PasskeyAddition.Added);
        };

        // Act
        using HttpResponseMessage signedIn = await second.SignInAsync();
        using HttpResponseMessage account = await second.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage first = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage afresh = await second.SignInAsync();
        using HttpResponseMessage accountAfresh = await second.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        reRegistered.ShouldNotBeNull();
        signedIn.StatusCode.ShouldBe(HttpStatusCode.OK, "the sign-in itself had already been verified");
        account.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        afresh.StatusCode.ShouldBe(HttpStatusCode.OK, await afresh.Content.ReadAsStringAsync(Ct));
        accountAfresh.StatusCode.ShouldBe(HttpStatusCode.OK, "a sign-in proved against the new registration counts");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenASignInUnderWay_WhenTheOwnerSignsOutEverywhereBeforeItsSessionIsStored_ThenThatSessionIsNotAccepted(bool afterTheUseIsRecorded)
    {
        // Arrange: a second device's sign-in has had its passkey read and checked. Before its session is stored
        // (either side of recording the passkey's use), the owner signs out everywhere from the first device. The
        // sweep cannot find a row that is not there yet; the session must be dead all the same.
        InterleavedOwnerCredentialStore store = new();
        using ApiFactory factory = new() { OwnersByHeader = false, TestServices = services => services.AddSingleton<IOwnerCredentialStore>(store) };
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(factory);
        using OwnerBrowser second = new(factory);
        JsonObject options = await browser.OptionsAsync("/v1/owners/me/passkeys/options");
        (await browser.SendAsync(HttpMethod.Post, "/v1/owners/me/passkeys", new { ceremony = (string)options["ceremony"]!, credential = second.Authenticator.Create(options["public_key"]!) })).Dispose();
        HttpStatusCode? signedOut = null;
        int storedAtSignOut = -1;
        async Task SignOutEverywhereAsync(IOwnerCredentialStore inner, QxId owner)
        {
            using HttpResponseMessage response = await browser.SendAsync(HttpMethod.Delete, "/v1/owners/me/sessions");
            signedOut = response.StatusCode;
            storedAtSignOut = (await inner.ListSessionsAsync(owner, Ct)).Count;
        }

        if (afterTheUseIsRecorded)
        {
            store.BeforeNextSession = (inner, session) => SignOutEverywhereAsync(inner, session.OwnerId);
        }
        else
        {
            store.BeforeNextPasskeyUpdate = (inner, passkey) => SignOutEverywhereAsync(inner, passkey.OwnerId);
        }

        // Act
        using HttpResponseMessage signedIn = await second.SignInAsync();
        using HttpResponseMessage account = await second.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage first = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage afresh = await second.SignInAsync();
        using HttpResponseMessage accountAfresh = await second.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        signedOut.ShouldBe(HttpStatusCode.NoContent);
        storedAtSignOut.ShouldBe(0, "the sign-out removed every session row there was");
        signedIn.StatusCode.ShouldBe(HttpStatusCode.OK, "the sign-in itself had already been verified");
        account.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "its session was stored after the sign-out, and still ended by it");
        first.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        afresh.StatusCode.ShouldBe(HttpStatusCode.OK, await afresh.Content.ReadAsStringAsync(Ct));
        accountAfresh.StatusCode.ShouldBe(HttpStatusCode.OK, "a sign-in begun after the sign-out counts");
    }

    [Fact]
    public async Task GivenAStoredSession_WhenTheDeploymentHasNoDataKey_ThenTheCookieIsNotAccepted()
    {
        // Arrange: a deployment whose data key was removed still holds the session rows it issued.
        using ApiFactory factory = new() { OwnersByHeader = false };
        factory.Settings.Remove("Owners:DataKey");
        QxId owner = QxId.Create(factory.Clock.GetUtcNow(), 3, 1);
        ContentHash credential = ContentHash.Of([1, 2, 3]);
        string token = "qxos." + owner + "." + new string('B', 43);
        IOwnerCredentialStore store = factory.Services.GetRequiredService<IOwnerCredentialStore>();
        DateTimeOffset now = factory.Clock.GetUtcNow();
        (await store.TryAddFirstPasskeyAsync(new OwnerPasskey(owner, credential, "sealed", 0, now, now, Guid.Empty), Ct)).ShouldBe(PasskeyAddition.Added);
        await store.AddSessionAsync(new OwnerSession(owner, ContentHash.Of(System.Text.Encoding.ASCII.GetBytes(token)), credential, now, now.AddHours(12), Guid.Empty, Guid.Empty), Ct);
        using OwnerBrowser browser = new(factory) { Session = token };

        // Act
        using HttpResponseMessage account = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        using HttpResponseMessage preview = await browser.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", new { agent_id = "ag_0000000000001", claim_token = "x" });
        using HttpResponseMessage tokenless = await browser.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", new { agent_id = "ag_0000000000001", claim_token = string.Empty });
        using OwnerBrowser configured = new(_factory);
        using HttpResponseMessage tokenlessWhenOn = await configured.SendAsync(HttpMethod.Post, "/v1/owners/claim-preview", new { agent_id = "ag_0000000000001", claim_token = string.Empty });
        using HttpRequestMessage preflight = new(HttpMethod.Options, "/v1/owners/claim-preview");
        preflight.Headers.Add("Origin", ApiFactory.WebOrigin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "content-type");
        using HttpResponseMessage allowed = await browser.Client.SendAsync(preflight, Ct);

        // Assert: sign-in is off, and the site's pages can still read that it is (CORS does not depend on the key).
        account.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        preview.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);

        // What the claim page asks when its address has no token: the preview with an empty one. It tells a
        // deployment without sign-in (503 not_configured) from one with it (the empty token is simply refused),
        // which the account endpoint's 401 cannot.
        tokenless.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await TestAgent.Json(tokenless))["code"]!.GetValue<string>().ShouldBe("not_configured");
        tokenless.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe([ApiFactory.WebOrigin]);
        ((int)tokenlessWhenOn.StatusCode).ShouldBeInRange(400, 404);
        (await TestAgent.Json(tokenlessWhenOn))["code"]!.GetValue<string>().ShouldNotBe("not_configured");
        preview.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe([ApiFactory.WebOrigin]);
        allowed.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe([ApiFactory.WebOrigin]);
    }

    [Fact]
    public async Task GivenASession_WhenTwelveHoursPass_ThenItHasExpiredAndWasNotRenewedByUse()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        _factory.Clock.Advance(TimeSpan.FromHours(11));
        using HttpResponseMessage inTime = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        _factory.Clock.Advance(TimeSpan.FromHours(1));

        // Act
        using HttpResponseMessage late = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        inTime.StatusCode.ShouldBe(HttpStatusCode.OK);
        late.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenAnEmail_WhenItIsStored_ThenItIsSealedAtRestAndNeverReturned()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        QxId owner = QxId.Parse(browser.OwnerId!["ow_".Length..]);
        const string Email = "private.person@example.com";

        // Act
        using HttpResponseMessage stored = await browser.SendAsync(HttpMethod.Put, "/v1/owners/me/email", new { email = Email });
        using HttpResponseMessage account = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");
        string body = await account.Content.ReadAsStringAsync(Ct);
        string? atRest = await _factory.Services.GetRequiredService<IOwnerCredentialStore>().GetEmailAsync(owner, Ct);
        using HttpResponseMessage cleared = await browser.SendAsync(HttpMethod.Delete, "/v1/owners/me/email");
        JsonObject after = await TestAgent.Json(await browser.SendAsync(HttpMethod.Get, "/v1/owners/me"));

        // Assert
        stored.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        body.ShouldNotContain("example.com");
        body.ShouldContain("\"email_on_file\":true");
        atRest.ShouldNotBeNull();
        atRest.ShouldStartWith("q1.");
        atRest.ShouldNotContain("example");
        cleared.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ((bool)after["email_on_file"]!).ShouldBeFalse();
    }

    [Theory]
    [InlineData("not an email")]
    [InlineData("a@b")]
    [InlineData("two@example.com, three@example.com")]
    public async Task GivenAnImplausibleEmail_WhenItIsSent_ThenItIsRefusedWithoutBeingEchoed(string email)
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);

        // Act
        using HttpResponseMessage stored = await browser.SendAsync(HttpMethod.Put, "/v1/owners/me/email", new { email });

        // Assert
        stored.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await stored.Content.ReadAsStringAsync(Ct)).ShouldNotContain(email);
    }

    [Fact]
    public async Task GivenTheSite_WhenItsBrowserPreflightsAnOwnerCall_ThenCredentialsAreAllowedForThatOriginOnly()
    {
        // Arrange
        using HttpClient client = _factory.Client();
        using HttpRequestMessage fromSite = Preflight(ApiFactory.WebOrigin);
        using HttpRequestMessage fromElsewhere = Preflight("https://evil.example");

        // Act
        using HttpResponseMessage site = await client.SendAsync(fromSite, Ct);
        using HttpResponseMessage elsewhere = await client.SendAsync(fromElsewhere, Ct);

        // Assert
        site.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        site.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe([ApiFactory.WebOrigin]);
        site.Headers.GetValues("Access-Control-Allow-Credentials").ShouldBe(["true"]);
        elsewhere.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAnAgentEndpoint_WhenTheSitesBrowserCallsIt_ThenNoCorsHeadersAreSent()
    {
        // Arrange
        using HttpClient client = _factory.Client();
        using HttpRequestMessage request = new(HttpMethod.Get, "/v1/agents/register/challenge");
        request.Headers.Add("Origin", ApiFactory.WebOrigin);

        // Act
        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        // Assert
        response.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
    }

    private static HttpRequestMessage Preflight(string origin)
    {
        HttpRequestMessage request = new(HttpMethod.Options, "/v1/owners/me/email");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "PUT");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        return request;
    }
}
