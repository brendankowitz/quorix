// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>The WebAuthn ceremonies: what a registration and a sign-in must prove, and what a ceremony token allows.</summary>
public sealed class OwnerPasskeyTests : IClassFixture<PasskeyApi>
{
    private readonly ApiFactory _factory;

    public OwnerPasskeyTests(PasskeyApi api) => _factory = api.Factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenADisplayName_WhenRegistrationOptionsAreRequested_ThenTheyDemandAVerifiedDiscoverablePasskeyForTheSite()
    {
        // Arrange
        using OwnerBrowser browser = new(_factory);

        // Act
        JsonObject options = await browser.OptionsAsync("/v1/owners/registration/options", new { display_name = "Acme Research" });

        // Assert
        JsonNode publicKey = options["public_key"]!;
        ((string)publicKey["rp"]!["id"]!).ShouldBe(ApiFactory.RelyingPartyId);
        ((string)publicKey["user"]!["name"]!).ShouldBe("Acme Research");
        ((string)publicKey["authenticatorSelection"]!["userVerification"]!).ShouldBe("required");
        ((string)publicKey["authenticatorSelection"]!["residentKey"]!).ShouldBe("required");
        ((string)publicKey["attestation"]!).ShouldBe("none");
        ((string)publicKey["challenge"]!).Length.ShouldBeGreaterThanOrEqualTo(22);
    }

    [Fact]
    public async Task GivenANewPasskey_WhenRegistrationCompletes_ThenTheOwnerExistsAndIsSignedIn()
    {
        // Arrange
        using OwnerBrowser browser = new(_factory);
        string name = OwnerBrowser.NewName();

        // Act
        using HttpResponseMessage registered = await browser.RegisterAsync(name);
        using HttpResponseMessage account = await browser.SendAsync(HttpMethod.Get, "/v1/owners/me");

        // Assert
        registered.StatusCode.ShouldBe(HttpStatusCode.Created, await registered.Content.ReadAsStringAsync(Ct));
        JsonObject body = await TestAgent.Json(account);
        account.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        ((string)body["owner_id"]!).ShouldBe(browser.OwnerId);
        ((string)body["display_name"]!).ShouldBe(name);
        body["passkeys"]!.AsArray().Count.ShouldBe(1);
        browser.Authenticator.UserHandle.ShouldBe(browser.OwnerId!["ow_".Length..]);
    }

    [Fact]
    public async Task GivenARegisteredPasskey_WhenItSignsIn_ThenANewSessionStartsForTheSameOwner()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        string owner = browser.OwnerId!;
        string first = browser.Session!;
        browser.Session = null;

        // Act
        using HttpResponseMessage signedIn = await browser.SignInAsync();

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.OK, await signedIn.Content.ReadAsStringAsync(Ct));
        browser.OwnerId.ShouldBe(owner);
        browser.Session.ShouldNotBeNull();
        browser.Session.ShouldNotBe(first);
    }

    [Theory]
    [InlineData("https://evil.quorix.test")]
    [InlineData("https://quorix.test.evil.example")]
    [InlineData("http://quorix.test")]
    [InlineData("https://api.test")]
    public async Task GivenACredentialMadeOnAnotherOrigin_WhenRegistrationCompletes_ThenItIsRefused(string origin)
    {
        // Arrange
        using OwnerBrowser browser = new(_factory);
        browser.Authenticator.Origin = origin;

        // Act
        using HttpResponseMessage registered = await browser.RegisterAsync();

        // Assert
        registered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await registered.Content.ReadAsStringAsync(Ct)).ShouldNotContain(origin);
        browser.Session.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnAssertionFromAnotherOrigin_WhenSignInCompletes_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        browser.Authenticator.Origin = "https://evil.quorix.test";

        // Act
        using HttpResponseMessage signedIn = await browser.SignInAsync();

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        browser.Session.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnAssertionMarkedCrossOrigin_WhenSignInCompletes_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        browser.Authenticator.CrossOrigin = true;

        // Act
        using HttpResponseMessage signedIn = await browser.SignInAsync();

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenAnAssertionForAnotherRelyingParty_WhenSignInCompletes_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        browser.Authenticator.RelyingPartyId = "evil.example";

        // Act
        using HttpResponseMessage signedIn = await browser.SignInAsync();

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenNoUserVerification_WhenRegistrationOrSignInCompletes_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser unverified = new(_factory);
        unverified.Authenticator.UserVerified = false;
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        browser.Authenticator.UserVerified = false;

        // Act
        using HttpResponseMessage registered = await unverified.RegisterAsync();
        using HttpResponseMessage signedIn = await browser.SignInAsync();

        // Assert
        registered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenAnAnsweredChallenge_WhenTheSameAnswerIsSentAgain_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        JsonObject options = await browser.OptionsAsync("/v1/owners/session/options");
        object answer = new { ceremony = (string)options["ceremony"]!, credential = browser.Authenticator.Get(options["public_key"]!) };

        // Act
        using HttpResponseMessage first = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", answer);
        using HttpResponseMessage replay = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", answer);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Ct));
        replay.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenAChallengeFromOneCeremony_WhenItsAnswerIsSentWithAnotherCeremony_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        JsonObject answered = await browser.OptionsAsync("/v1/owners/session/options");
        JsonObject other = await browser.OptionsAsync("/v1/owners/session/options");

        // Act
        using HttpResponseMessage signedIn = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", new { ceremony = (string)other["ceremony"]!, credential = browser.Authenticator.Get(answered["public_key"]!) });

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenAnExpiredCeremony_WhenItCompletes_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        JsonObject options = await browser.OptionsAsync("/v1/owners/session/options");
        _factory.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        // Act
        using HttpResponseMessage signedIn = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", new { ceremony = (string)options["ceremony"]!, credential = browser.Authenticator.Get(options["public_key"]!) });

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("q1.AAAAAAAA.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("not a ceremony")]
    public async Task GivenAForgedCeremony_WhenItCompletes_ThenItIsRefused(string ceremony)
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        JsonObject options = await browser.OptionsAsync("/v1/owners/session/options");

        // Act
        using HttpResponseMessage signedIn = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", new { ceremony, credential = browser.Authenticator.Get(options["public_key"]!) });

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("{\"ceremony\":\"x\"}")]
    [InlineData("{\"ceremony\":\"x\",\"credential\":null}")]
    [InlineData("{\"ceremony\":\"x\",\"credential\":\"text\"}")]
    [InlineData("{\"credential\":{}}")]
    [InlineData("{}")]
    public async Task GivenACompletionWithoutACredentialObject_WhenItIsSent_ThenItIsRefusedNotAServerError(string body)
    {
        // Arrange
        using OwnerBrowser browser = new(_factory);
        using HttpRequestMessage signIn = Completion("/v1/owners/session", body);
        using HttpRequestMessage registration = Completion("/v1/owners/registration", body);

        // Act
        using HttpResponseMessage signedIn = await browser.Client.SendAsync(signIn, Ct);
        using HttpResponseMessage registered = await browser.Client.SendAsync(registration, Ct);

        // Assert
        ((int)signedIn.StatusCode).ShouldBeInRange(400, 401);
        registered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GivenASignInCeremony_WhenItIsUsedToRegister_ThenItIsRefusedAndTheReverse()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        JsonObject signIn = await browser.OptionsAsync("/v1/owners/session/options");
        JsonObject registration = await browser.OptionsAsync("/v1/owners/registration/options", new { display_name = OwnerBrowser.NewName() });
        using OwnerBrowser other = new(_factory);

        // Act
        using HttpResponseMessage registered = await browser.SendAsync(HttpMethod.Post, "/v1/owners/registration", new { ceremony = (string)signIn["ceremony"]!, credential = other.Authenticator.Create(registration["public_key"]!) });
        using HttpResponseMessage signedIn = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", new { ceremony = (string)registration["ceremony"]!, credential = browser.Authenticator.Get(signIn["public_key"]!) });

        // Assert
        registered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenACountingAuthenticator_WhenItsCounterGoesBack_ThenSignInIsRefused()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Authenticator.Counter = 5;
        using HttpResponseMessage ahead = await browser.SignInAsync();
        browser.Session = null;
        browser.Authenticator.Counter = 3;

        // Act
        using HttpResponseMessage cloned = await browser.SignInAsync();
        browser.Authenticator.Counter = 6;
        using HttpResponseMessage genuine = await browser.SignInAsync();

        // Assert
        ahead.StatusCode.ShouldBe(HttpStatusCode.OK, await ahead.Content.ReadAsStringAsync(Ct));
        cloned.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        genuine.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenAnAssertionNamingAnotherOwner_WhenSignInCompletes_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser victim = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser attacker = await OwnerBrowser.SignedUpAsync(_factory);
        attacker.Session = null;
        attacker.Authenticator.UserHandle = victim.Authenticator.UserHandle;

        // Act
        using HttpResponseMessage signedIn = await attacker.SignInAsync();

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        attacker.Session.ShouldBeNull();
    }

    [Fact]
    public async Task GivenARegisteredPasskey_WhenItRegistersAgain_ThenItIsRefusedAndNoSecondOwnerSignsIn()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;

        // Act
        using HttpResponseMessage again = await browser.RegisterAsync();

        // Assert
        again.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        browser.Session.ShouldBeNull();
    }

    [Fact]
    public async Task GivenATakenDisplayName_WhenAnotherPersonStartsRegisteringIt_ThenNoPasskeyOptionsAreIssuedWhateverItsCase()
    {
        // Arrange
        string name = OwnerBrowser.NewName();
        using OwnerBrowser first = await OwnerBrowser.SignedUpAsync(_factory, name);
        using OwnerBrowser second = new(_factory);

        // Act: refused before the browser is asked to create a passkey, so none is left unusable on the device.
        using HttpResponseMessage options = await second.SendAsync(HttpMethod.Post, "/v1/owners/registration/options", new { display_name = name.ToUpperInvariant() });
        string body = await options.Content.ReadAsStringAsync(Ct);

        // Assert
        options.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        body.ShouldNotContain("public_key");
        body.ShouldNotContain("ceremony");
        second.Session.ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("someone@example.com")]
    [InlineData("<script>")]
    public async Task GivenADisplayNameOutsideTheRule_WhenRegistrationStarts_ThenItIsRefused(string name)
    {
        // Arrange
        using OwnerBrowser browser = new(_factory);

        // Act
        using HttpResponseMessage options = await browser.SendAsync(HttpMethod.Post, "/v1/owners/registration/options", new { display_name = name });

        // Assert
        options.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GivenAStoredPasskey_WhenItsRowIsRead_ThenTheCredentialIsSealedAndIndexedOnlyByHash()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        QxId owner = QxId.Parse(browser.OwnerId!["ow_".Length..]);
        string credentialId = System.Buffers.Text.Base64Url.EncodeToString(browser.Authenticator.CredentialId);

        // Act
        IReadOnlyList<OwnerPasskey> passkeys = await _factory.Services.GetRequiredService<IOwnerCredentialStore>().ListPasskeysAsync(owner, Ct);

        // Assert
        OwnerPasskey stored = passkeys.ShouldHaveSingleItem();
        stored.SealedCredential.ShouldStartWith("q1.");
        stored.SealedCredential.ShouldNotContain(credentialId);
        stored.CredentialHash.Value.ShouldNotContain(credentialId);
    }

    [Fact]
    public async Task GivenASecondAuthenticator_WhenTheOwnerAddsIt_ThenEitherPasskeySignsInAndTheLastCannotBeRemoved()
    {
        // Arrange
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser second = new(_factory);
        JsonObject options = await browser.OptionsAsync("/v1/owners/me/passkeys/options");

        // Act
        using HttpResponseMessage added = await browser.SendAsync(HttpMethod.Post, "/v1/owners/me/passkeys", new { ceremony = (string)options["ceremony"]!, credential = second.Authenticator.Create(options["public_key"]!) });
        using HttpResponseMessage signedIn = await second.SignInAsync();
        string firstId = ContentHash.Of(browser.Authenticator.CredentialId).Value;
        string secondId = ContentHash.Of(second.Authenticator.CredentialId).Value;
        using HttpResponseMessage removed = await second.SendAsync(HttpMethod.Delete, $"/v1/owners/me/passkeys/{firstId}");
        using HttpResponseMessage last = await second.SendAsync(HttpMethod.Delete, $"/v1/owners/me/passkeys/{secondId}");

        // Assert
        added.StatusCode.ShouldBe(HttpStatusCode.Created, await added.Content.ReadAsStringAsync(Ct));
        signedIn.StatusCode.ShouldBe(HttpStatusCode.OK, await signedIn.Content.ReadAsStringAsync(Ct));
        second.OwnerId.ShouldBe(browser.OwnerId);
        removed.StatusCode.ShouldBe(HttpStatusCode.OK, await removed.Content.ReadAsStringAsync(Ct));
        last.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task GivenAnAdditionCeremonyOfOneOwner_WhenAnotherOwnerCompletesIt_ThenItIsRefused()
    {
        // Arrange
        using OwnerBrowser victim = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser attacker = await OwnerBrowser.SignedUpAsync(_factory);
        using OwnerBrowser spare = new(_factory);
        JsonObject options = await attacker.OptionsAsync("/v1/owners/me/passkeys/options");

        // Act
        using HttpResponseMessage added = await victim.SendAsync(HttpMethod.Post, "/v1/owners/me/passkeys", new { ceremony = (string)options["ceremony"]!, credential = spare.Authenticator.Create(options["public_key"]!) });

        // Assert
        added.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static HttpRequestMessage Completion(string path, string body)
    {
        HttpRequestMessage request = new(HttpMethod.Post, path) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("Origin", ApiFactory.WebOrigin);
        return request;
    }
}
