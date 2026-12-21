// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Medino;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.RegisterOwner;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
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
    [InlineData(",\"credential\":null")]
    [InlineData(",\"credential\":\"text\"")]
    [InlineData(",\"credential\":5")]
    [InlineData(",\"credential\":[]")]
    [InlineData(",\"credential\":{}")]
    [InlineData(",\"credential\":{\"id\":5,\"response\":\"text\"}")]
    [InlineData(",\"credential\":{\"id\":\"AA\",\"rawId\":\"AA\",\"type\":\"public-key\",\"response\":{}}")]
    public async Task GivenAnUnspentCeremony_WhenItIsCompletedWithAMalformedCredential_ThenItIsRefusedNotAServerErrorAndTheCeremonyIsSpent(string credential)
    {
        // Arrange: each completion carries a ceremony this API just issued, so nothing but the credential is
        // wrong and the refusal comes from the code that reads the credential.
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        using OwnerBrowser fresh = new(_factory);
        JsonObject signInOptions = await browser.OptionsAsync("/v1/owners/session/options");
        JsonObject registrationOptions = await fresh.OptionsAsync("/v1/owners/registration/options", new { display_name = OwnerBrowser.NewName() });
        string signInCeremony = (string)signInOptions["ceremony"]!;
        string registrationCeremony = (string)registrationOptions["ceremony"]!;
        using HttpRequestMessage signIn = Completion("/v1/owners/session", $"{{\"ceremony\":\"{signInCeremony}\"{credential}}}");
        using HttpRequestMessage registration = Completion("/v1/owners/registration", $"{{\"ceremony\":\"{registrationCeremony}\"{credential}}}");

        // Act
        using HttpResponseMessage signedIn = await browser.Client.SendAsync(signIn, Ct);
        using HttpResponseMessage registered = await fresh.Client.SendAsync(registration, Ct);
        using HttpResponseMessage signInAgain = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", new { ceremony = signInCeremony, credential = browser.Authenticator.Get(signInOptions["public_key"]!) });
        using HttpResponseMessage registerAgain = await fresh.SendAsync(HttpMethod.Post, "/v1/owners/registration", new { ceremony = registrationCeremony, credential = fresh.Authenticator.Create(registrationOptions["public_key"]!) });

        // Assert
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        registered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        signedIn.Headers.Contains("Set-Cookie").ShouldBeFalse();
        registered.Headers.Contains("Set-Cookie").ShouldBeFalse();

        // The ceremony was opened and spent, which only a completion that got as far as the credential does.
        signInAgain.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        registerAgain.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        browser.Session.ShouldBeNull();
        fresh.Session.ShouldBeNull();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"ceremony\":\"x\"}")]
    [InlineData("{\"credential\":{}}")]
    [InlineData("{\"ceremony\":5,\"credential\":{}}")]
    public async Task GivenACompletionWithoutACeremonyOrACredential_WhenItIsSent_ThenItIsRefusedNotAServerError(string body)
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
    public async Task GivenACeremonyTokenSpeltAnotherWay_WhenItIsReplayedAfterItsUse_ThenItIsRefused()
    {
        // Arrange: base64url text decodes the same with padding added, and with other characters whose extra
        // bits are unused. Each spelling opens the same ceremony, so each must be the same single use.
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory);
        browser.Session = null;
        JsonObject options;
        string ceremony;
        List<string> spellings;
        int issued = 0;
        do
        {
            // A token whose length leaves no unused bits and needs no padding has one spelling only; ask again.
            options = await browser.OptionsAsync("/v1/owners/session/options");
            ceremony = (string)options["ceremony"]!;
            spellings = OtherSpellings(ceremony);
        }
        while (spellings.Count == 0 && ++issued < 8);

        JsonNode assertion = browser.Authenticator.Get(options["public_key"]!);

        // Act
        using HttpResponseMessage first = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", new { ceremony, credential = assertion });
        browser.Session = null;
        List<HttpStatusCode> replays = [];
        foreach (string spelling in spellings.Take(4))
        {
            using HttpResponseMessage replay = await browser.SendAsync(HttpMethod.Post, "/v1/owners/session", new { ceremony = spelling, credential = assertion });
            replays.Add(replay.StatusCode);
        }

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Ct));
        spellings.ShouldNotBeEmpty("the token has at least one other spelling to try");
        replays.ShouldAllBe(status => status == HttpStatusCode.Unauthorized);
        browser.Session.ShouldBeNull();
    }

    [Fact]
    public async Task GivenASignInVerified_WhenThePasskeyRowChangesBeforeItsUseIsRecorded_ThenNoSessionIsIssuedEvenWithoutACounter()
    {
        // Arrange: another request wrote the passkey's row after this sign-in's assertion was checked against it.
        // The authenticator keeps no counter (zero), which used to let the sign-in through.
        InterleavedOwnerCredentialStore store = new();
        using ApiFactory factory = new() { OwnersByHeader = false, TestServices = services => services.AddSingleton<IOwnerCredentialStore>(store) };
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(factory);
        browser.Session = null;
        store.BeforeNextPasskeyUpdate = async (inner, passkey) =>
        {
            Versioned<OwnerPasskey> stored = (await inner.GetPasskeyAsync(passkey.OwnerId, passkey.CredentialHash, Ct))!;
            (await inner.UpdatePasskeyAsync(stored.Value with { LastUsedAt = stored.Value.LastUsedAt.AddSeconds(1) }, stored.Version, Ct)).Status.ShouldBe(ConditionalWriteStatus.Updated);
        };

        // Act
        using HttpResponseMessage overtaken = await browser.SignInAsync();
        string? afterOvertaken = browser.Session;
        using HttpResponseMessage retried = await browser.SignInAsync();

        // Assert
        browser.Authenticator.Counter.ShouldBe(0u);
        overtaken.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        afterOvertaken.ShouldBeNull();
        retried.StatusCode.ShouldBe(HttpStatusCode.OK, await retried.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenTheLastRegistrationPermitWentOnTheOptions_WhenTheNewPasskeyIsSent_ThenTheRegistrationCompletes()
    {
        // Arrange: one registration an hour from this network. Starting the ceremony uses it.
        using ApiFactory factory = new() { OwnersByHeader = false };
        factory.Settings["Abuse:RateLimits:RegistrationPerHour"] = "1";
        using OwnerBrowser browser = new(factory);
        JsonObject options = await browser.OptionsAsync("/v1/owners/registration/options", new { display_name = OwnerBrowser.NewName() });

        // Act
        using HttpResponseMessage moreOptions = await browser.SendAsync(HttpMethod.Post, "/v1/owners/registration/options", new { display_name = OwnerBrowser.NewName() });
        using HttpResponseMessage completed = await browser.SendAsync(HttpMethod.Post, "/v1/owners/registration", new { ceremony = (string)options["ceremony"]!, credential = browser.Authenticator.Create(options["public_key"]!) });
        using HttpResponseMessage again = await browser.SendAsync(HttpMethod.Post, "/v1/owners/registration", new { ceremony = "x", credential = new { } });

        // Assert: the passkey the browser created is linked, and completions have a bound of their own.
        moreOptions.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        completed.StatusCode.ShouldBe(HttpStatusCode.Created, await completed.Content.ReadAsStringAsync(Ct));
        again.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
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

    // Synthetic values in the shapes the secret scanner knows; each fits the display-name rule (letters, digits,
    // spaces and . _ -, at most 64 characters), so only the safety check stands between it and publication.
    public static TheoryData<string> CredentialShapedNames => new()
    {
        "qx" + "os.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi",
        "qx" + "os.01JF8ZK3M5N7P.abcdefghijklmnopqrstuvwx",
        "qx" + "at.01JF8ZK3M5N7P.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEyMzQ1Njc4OWFi",
        "my q1" + ".0a1b2c3d.Zm9vYmFyYmF6cXV4cXV1eHh5enp5MDEy",
        "gh" + "p_abcdefghijklmnopqrstuvwxyz0123456789",
        "password Tr0ub4dorX3xKq9Zp2Lm7",
    };

    [Theory]
    [MemberData(nameof(CredentialShapedNames))]
    public async Task GivenADisplayNameShapedLikeACredential_WhenRegistrationStarts_ThenNoPasskeyOptionsAreIssued(string name)
    {
        // Arrange
        using OwnerBrowser browser = new(_factory);

        // Act: refused before the browser is asked to create a passkey, like a taken name.
        using HttpResponseMessage options = await browser.SendAsync(HttpMethod.Post, "/v1/owners/registration/options", new { display_name = name });
        string body = await options.Content.ReadAsStringAsync(Ct);

        // Assert
        ((int)options.StatusCode).ShouldBeInRange(400, 422, body);
        ((string)JsonNode.Parse(body)!["code"]!).ShouldBe("unsafe_content", body);
        body.ShouldNotContain("public_key");
        body.ShouldNotContain("ceremony");
        body.ShouldNotContain(name, Case.Sensitive, "the refusal does not echo the value");
    }

    [Theory]
    [MemberData(nameof(CredentialShapedNames))]
    public async Task GivenADisplayNameShapedLikeACredential_WhenTheOwnerRecordIsCreated_ThenItIsRefusedAndNothingIsStored(string name)
    {
        // Arrange: the request the completed ceremony sends, as if the options step had not been asked first.
        OperatorOwnerLabel.TryParse(name, out OperatorOwnerLabel? label).ShouldBeTrue("the value fits the display-name rule");
        QxId ownerId = QxId.Create(_factory.Clock.GetUtcNow().AddYears(7).AddSeconds(Random.Shared.Next(1, 30_000_000)), 5, Random.Shared.Next(4096));
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();

        // Act
        QxResult<Owner> registered = await scope.ServiceProvider.GetRequiredService<IMediator>().SendAsync(new RegisterOwner(ownerId, label!), Ct);

        // Assert
        registered.IsSuccess.ShouldBeFalse();
        registered.Error!.Code.ShouldBe(QxErrorCodes.Unsafe);
        IOwnerStore owners = _factory.Services.GetRequiredService<IOwnerStore>();
        (await owners.FindOperatorOwnerAsync(label!, Ct)).ShouldBeNull("the name was not reserved");
        (await owners.GetAsync(ownerId, Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData("Ada Lovelace")]
    [InlineData("north-star_capital 2")]
    [InlineData("J. R. Hartley")]
    public async Task GivenAnOrdinaryDisplayName_WhenAPersonRegistersUnderIt_ThenTheAccountIsCreatedWithThatName(string name)
    {
        // Arrange: made unique, since names are; the suffix is as ordinary as the rest.
        string unique = name + " " + Random.Shared.Next(100000, 999999);

        // Act
        using OwnerBrowser browser = await OwnerBrowser.SignedUpAsync(_factory, unique);
        JsonObject account = await TestAgent.Json(await browser.SendAsync(HttpMethod.Get, "/v1/owners/me"));

        // Assert
        ((string)account["display_name"]!).ShouldBe(unique);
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

    /// <summary>Other texts that decode to the same bytes as the token's base64url part: padding, and last characters that differ only in unused bits.</summary>
    private static List<string> OtherSpellings(string ceremony)
    {
        int start = ceremony.LastIndexOf('.') + 1;
        byte[] bytes = System.Buffers.Text.Base64Url.DecodeFromChars(ceremony.AsSpan(start));
        List<string> spellings = [];
        if ((ceremony.Length - start) % 4 != 0)
        {
            spellings.Add(ceremony + new string('=', 4 - ((ceremony.Length - start) % 4)));
        }

        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        foreach (char last in Alphabet.Where(c => c != ceremony[^1]))
        {
            string candidate = ceremony[..^1] + last;
            try
            {
                if (System.Buffers.Text.Base64Url.DecodeFromChars(candidate.AsSpan(start)).AsSpan().SequenceEqual(bytes))
                {
                    spellings.Add(candidate);
                }
            }
            catch (FormatException)
            {
                // A decoder that refuses this spelling leaves nothing to replay.
            }
        }

        return spellings;
    }

    private static HttpRequestMessage Completion(string path, string body)
    {
        HttpRequestMessage request = new(HttpMethod.Post, path) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("Origin", ApiFactory.WebOrigin);
        return request;
    }
}
