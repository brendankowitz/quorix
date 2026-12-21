// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Quorix.Api.Security;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>
/// The API host on InMemory storage, run as Production so every fail-closed default applies. A fake
/// clock drives tokens and signatures; owners and moderators are identified by test headers (unless
/// <see cref="OwnersByHeader"/> is off, when both come from the real passkey session and the moderator role); the
/// connection's peer address comes from <see cref="PeerHeader"/> (a public address by default).
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string BaseUrl = "https://api.test";
    public const string PeerHeader = "X-Test-Peer";
    public const string OwnerHeader = "X-Test-Owner";
    public const string ModeratorHeader = "X-Test-Moderator";
    public const string RulesVersion = "test-rules";
    public const int Difficulty = 6;
    public const string RelyingPartyId = "quorix.test";
    public const string WebOrigin = "https://quorix.test";

    private readonly Dictionary<string, string?> _settings;

    public ApiFactory()
    {
        _settings = new Dictionary<string, string?>
        {
            ["Api:Storage"] = "InMemory",
            ["Api:InstanceId"] = "3",
            ["Api:PublicBaseUrl"] = BaseUrl,
            ["Rules:CurrentVersion"] = RulesVersion,
            ["Onboarding:ClaimPage"] = "https://quorix.test/claim",
            ["Abuse:Registration:ChallengeKey"] = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()),
            ["Abuse:Registration:Difficulty"] = Difficulty.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Abuse:RateLimits:AnonymousPerMinute"] = "10000",
            ["Abuse:RateLimits:AgentPerMinute"] = "10000",
            ["Abuse:RateLimits:RegistrationPerHour"] = "10000",
            ["Abuse:RateLimits:TokenPerMinute"] = "10000",
            ["Abuse:RateLimits:RevokePerMinute"] = "10000",
            ["Abuse:AutoThrottle:Threshold"] = "10000",
            ["Abuse:TokenFailures:Threshold"] = "10000",
            ["Owners:RelyingPartyId"] = RelyingPartyId,
            ["Owners:WebOrigins:0"] = WebOrigin,
            ["Owners:WebOrigins:1"] = "https://www.quorix.test",
            ["Owners:DataKey"] = Convert.ToBase64String(Enumerable.Range(100, 32).Select(i => (byte)i).ToArray()),
        };
    }

    /// <summary>Configuration for the host; change it before the first client is created.</summary>
    public IDictionary<string, string?> Settings => _settings;

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>
    /// When true (the default) an owner is whoever <see cref="OwnerHeader"/> names, so tests of other features
    /// need no passkey. Set it to false, before the first client, to run the real session sign-in.
    /// </summary>
    public bool OwnersByHeader { get; set; } = true;

    /// <summary>Extra registrations (test doubles), applied before storage; set it before the first client.</summary>
    public Action<IServiceCollection>? TestServices { get; set; }

    /// <summary>
    /// A client calling the API at its public origin (<see cref="BaseUrl"/>), or at <paramref name="origin"/>. It
    /// keeps no cookies: a test that needs the session cookie sends it itself (<see cref="OwnerBrowser"/>).
    /// </summary>
    public HttpClient Client(string peer = "203.0.113.10", Uri? origin = null)
    {
        HttpClient client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false, BaseAddress = origin ?? new Uri(BaseUrl) });
        client.DefaultRequestHeaders.Add(PeerHeader, peer);
        return client;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The container owns the registered instances.")]
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(_settings));
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter, PeerAddressStartupFilter>();
            services.AddSingleton<TimeProvider>(Clock);
            if (OwnersByHeader)
            {
                services.AddSingleton<IOwnerAuthenticator, HeaderOwnerAuthenticator>();
                services.AddSingleton<IModeratorAuthenticator, HeaderModeratorAuthenticator>();
            }

            TestServices?.Invoke(services);
        });
    }

    /// <summary>Sets the connection's remote address from <see cref="PeerHeader"/> before anything else runs, as a socket would.</summary>
    private sealed class PeerAddressStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers[PeerHeader].FirstOrDefault() ?? "203.0.113.10");
                await nextMiddleware(context);
            });
            next(app);
        };
    }

    private sealed class HeaderOwnerAuthenticator : IOwnerAuthenticator
    {
        public Task<QxId?> AuthenticateAsync(Microsoft.AspNetCore.Http.HttpContext context, CancellationToken cancellationToken) =>
            Task.FromResult(QxId.TryParse(context.Request.Headers[OwnerHeader].FirstOrDefault(), out QxId id) ? id : (QxId?)null);
    }

    private sealed class HeaderModeratorAuthenticator : IModeratorAuthenticator
    {
        public Task<QxId?> AuthenticateAsync(Microsoft.AspNetCore.Http.HttpContext context, CancellationToken cancellationToken) =>
            Task.FromResult(QxId.TryParse(context.Request.Headers[ModeratorHeader].FirstOrDefault(), out QxId id) ? id : (QxId?)null);
    }
}
