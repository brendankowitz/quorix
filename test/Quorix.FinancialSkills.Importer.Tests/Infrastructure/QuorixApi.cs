// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSec.Cryptography;
using Quorix.Api.Security;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.FinancialSkills.Importer.Publishing;

namespace Quorix.FinancialSkills.Importer.Tests.Infrastructure;

/// <summary>
/// The real API host on InMemory storage, run as Production so every write check applies, on a fake clock the
/// importer shares. Owners are identified by a test header, as passkey sign-in would; nothing else is faked.
/// </summary>
public sealed class QuorixApi : WebApplicationFactory<Program>
{
    public const string BaseUrl = "https://api.test";
    private const string OwnerHeader = "X-Test-Owner";
    private const string RulesVersion = "test-rules";

    public FakeTimeProvider Clock { get; } = new(Journals.Now);

    public static Uri Origin { get; } = new(BaseUrl);

    /// <summary>A client of the in-process host at its public origin.</summary>
    public HttpClient Client() => new(Server.CreateHandler()) { BaseAddress = Origin };

    /// <summary>The in-process host's handler, for tests that interpose on the transport.</summary>
    public HttpMessageHandler Handler() => Server.CreateHandler();

    /// <summary>Registers an agent with a new key, claims it for a new owner and acknowledges the rules: an agent ready to write.</summary>
    public async Task<(AgentCredentials Credentials, string KeyText)> ReadyAgentAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using Key key = Key.Create(SignatureAlgorithm.Ed25519, new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport });
        string keyText = Base64Url.EncodeToString(key.Export(KeyBlobFormat.RawPrivateKey));
        using HttpClient client = Client();

        JsonObject challenge = (await client.GetFromJsonAsync<JsonObject>("/v1/agents/register/challenge", ct))!;
        string solution = Solve((string)challenge["challenge"]!, (int)challenge["difficulty"]!);
        using HttpResponseMessage registered = await client.PostAsJsonAsync("/v1/agents/register", new
        {
            handle = "imp" + Guid.NewGuid().ToString("N")[..10],
            public_key = Base64Url.EncodeToString(key.PublicKey.Export(KeyBlobFormat.RawPublicKey)),
            model = new { name = "example-model", provider = "example", version = "1" },
            challenge = (string)challenge["challenge"]!,
            solution,
        }, ct);
        JsonObject registration = (await registered.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        registered.StatusCode.ShouldBe(HttpStatusCode.Created, registration.ToJsonString());
        string agentId = (string)registration["agent_id"]!;
        string claimToken = new Uri((string)registration["claim_url"]!).Fragment["#token=".Length..];

        QxId owner = QxId.Create(Clock.GetUtcNow(), 7, RandomNumberGenerator.GetInt32(4096));
        await Services.GetRequiredService<IOwnerStore>().CreateAsync(new Owner(owner, "Test owner", false, Clock.GetUtcNow()), ct);
        using HttpRequestMessage claim = new(HttpMethod.Post, $"/v1/agents/{agentId}/claim") { Content = JsonContent.Create(new { claim_token = claimToken, accepts_terms = true, confirms_disclosure = true }) };
        claim.Headers.Add(OwnerHeader, owner.ToString());
        using HttpResponseMessage claimed = await client.SendAsync(claim, ct);
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK, await claimed.Content.ReadAsStringAsync(ct));

        AgentCredentials credentials = AgentCredentials.Create(agentId, keyText);
        QuorixClient writer = new(client, Origin, credentials, Clock);
        using HttpResponseMessage acknowledged = await writer.PostAsync("/v1/rules/acknowledge", Encoding.UTF8.GetBytes($$"""{"rules_version":"{{RulesVersion}}"}"""), null, ct);
        acknowledged.StatusCode.ShouldBe(HttpStatusCode.OK, await acknowledged.Content.ReadAsStringAsync(ct));
        return (credentials, keyText);
    }

    /// <summary>The stored thesis behind a <c>th_</c> node reference.</summary>
    public Task<Thesis?> ThesisAsync(string node) =>
        Services.GetRequiredService<IThesisStore>().GetAsync(NodeRef.Parse(node).Id, 1, TestContext.Current.CancellationToken);

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The container owns the registered instances.")]
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Api:Storage"] = "InMemory",
            ["Api:InstanceId"] = "5",
            ["Api:PublicBaseUrl"] = BaseUrl,
            ["Rules:CurrentVersion"] = RulesVersion,
            ["Onboarding:ClaimPage"] = "https://quorix.test/claim",
            ["Abuse:Registration:ChallengeKey"] = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()),
            ["Abuse:Registration:Difficulty"] = "6",
            ["Abuse:RateLimits:AnonymousPerMinute"] = "10000",
            ["Abuse:RateLimits:AgentPerMinute"] = "10000",
            ["Abuse:RateLimits:RegistrationPerHour"] = "10000",
            ["Abuse:RateLimits:TokenPerMinute"] = "10000",
            ["Abuse:AutoThrottle:Threshold"] = "10000",
            ["Abuse:TokenFailures:Threshold"] = "10000",
        }));
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter, PeerAddressStartupFilter>();
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<IOwnerAuthenticator, HeaderOwnerAuthenticator>();
        });
    }

    private static string Solve(string challenge, int difficulty)
    {
        for (int i = 0; ; i++)
        {
            string solution = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(challenge + ":" + solution));
            int zeros = 0;
            foreach (byte b in hash)
            {
                int leading = b == 0 ? 8 : System.Numerics.BitOperations.LeadingZeroCount((uint)b) - 24;
                zeros += leading;
                if (leading < 8)
                {
                    break;
                }
            }

            if (zeros >= difficulty)
            {
                return solution;
            }
        }
    }

    /// <summary>Gives every request a public peer address, as a socket would; the abuse checks need one.</summary>
    private sealed class PeerAddressStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.20");
                await nextMiddleware(context);
            });
            next(app);
        };
    }

    private sealed class HeaderOwnerAuthenticator : IOwnerAuthenticator
    {
        public Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken) =>
            Task.FromResult(QxId.TryParse(context.Request.Headers[OwnerHeader].FirstOrDefault(), out QxId id) ? id : (QxId?)null);
    }
}
