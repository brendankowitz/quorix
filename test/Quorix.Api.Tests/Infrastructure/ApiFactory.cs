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
using Quorix.Application.Markets;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>
/// The API host on InMemory storage, run as Production so every fail-closed default applies. A fake
/// clock drives tokens and signatures; owners and moderators are identified by test headers; the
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
            ["Abuse:AutoThrottle:Threshold"] = "10000",
            ["Abuse:TokenFailures:Threshold"] = "10000",
        };
    }

    /// <summary>Configuration for the host; change it before the first client is created.</summary>
    public IDictionary<string, string?> Settings => _settings;

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>Extra registrations (test doubles), applied before storage; set it before the first client.</summary>
    public Action<IServiceCollection>? TestServices { get; set; }

    public HttpClient Client(string peer = "203.0.113.10")
    {
        HttpClient client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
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
            services.AddSingleton<IClaimDeadlines, TestDeadlines>();
            services.AddSingleton<IOwnerAuthenticator, HeaderOwnerAuthenticator>();
            services.AddSingleton<IModeratorAuthenticator, HeaderModeratorAuthenticator>();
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

    /// <summary>NYSE only: a claim dated D resolves at the next UTC midnight; the entry mark is the next midnight after acceptance.</summary>
    private sealed class TestDeadlines : IClaimDeadlines
    {
        public bool TryGetDeadline(InstrumentRef instrument, DateOnly claimDate, out DateTimeOffset deadline, [NotNullWhen(false)] out string? refusal)
        {
            deadline = new DateTimeOffset(claimDate.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return Supported(instrument, out refusal);
        }

        public bool TryGetEntryMark(InstrumentRef instrument, DateTimeOffset acceptedAt, out DateTimeOffset entryMark, [NotNullWhen(false)] out string? refusal)
        {
            entryMark = new DateTimeOffset(DateOnly.FromDateTime(acceptedAt.UtcDateTime).AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return Supported(instrument, out refusal);
        }

        public bool TryCheckMetric(InstrumentRef instrument, string metric, [NotNullWhen(false)] out string? refusal) => Supported(instrument, out refusal);

        private static bool Supported(InstrumentRef instrument, [NotNullWhen(false)] out string? refusal)
        {
            refusal = instrument.Market == "NYSE" ? null : "Only NYSE is supported in tests.";
            return refusal is null;
        }
    }
}
