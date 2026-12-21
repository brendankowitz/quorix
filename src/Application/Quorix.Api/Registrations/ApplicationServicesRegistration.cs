// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text;
using Autofac;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;
using Quorix.Application.Configuration;
using Quorix.Application.Infrastructure;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;
using Quorix.Markets;

namespace Quorix.Api.Registrations;

/// <summary>
/// Autofac registrations for the application layer (Medino mediator, handlers, behaviors) and what it
/// needs from the host. Missing configuration fails the requests that need it (503), never startup.
/// </summary>
internal static class ApplicationServicesRegistration
{
    public static ContainerBuilder AddApplicationServices(this ContainerBuilder builder, IConfiguration configuration, StorageMode storage)
    {
        builder.RegisterModule<ApplicationModule>();
        builder.RegisterType<ApiServerVocabulary>().As<IServerVocabulary>().SingleInstance();
        builder.RegisterInstance(TimeProvider.System).As<TimeProvider>().IfNotRegistered(typeof(TimeProvider));

        // The ID instance: fixed by configuration (development, tests, one-off tools), else leased from
        // storage so no two running processes share one, else none (IDs refused with 503, /ready unhealthy).
        ApiOptions api = configuration.GetSection(ApiOptions.SectionName).Get<ApiOptions>() ?? new ApiOptions();
        if (api.InstanceId is { } instance)
        {
            builder.RegisterInstance(new QxIdGeneratorOptions { InstanceId = instance });
        }
        else if (storage == StorageMode.None)
        {
            builder.RegisterType<NoInstance>().As<IInstanceIdSource>().SingleInstance();
        }
        else
        {
            builder.RegisterType<InstanceSlotLeaser>().AsSelf().As<IInstanceIdSource>().SingleInstance();
        }

        builder.Register(_ => new RulesOptions
        {
            CurrentVersion = configuration["Rules:CurrentVersion"] is { Length: > 0 } version
                ? version
                : throw new ServiceNotConfiguredException("Rules:CurrentVersion is not configured."),
        }).SingleInstance();
        builder.Register(_ => new OnboardingOptions
        {
            ClaimPage = Uri.TryCreate(configuration["Onboarding:ClaimPage"], UriKind.Absolute, out Uri? page)
                ? page
                : throw new ServiceNotConfiguredException("Onboarding:ClaimPage is not configured."),
        }).SingleInstance();

        // Search cursors are sealed under a key every replica derives from the registration challenge key, a
        // secret they already share; a purpose label of its own keeps the two uses apart.
        builder.Register(c => CursorProtector(c.Resolve<IOptions<AbuseOptions>>().Value.Registration.ChallengeKey, c.Resolve<IHostEnvironment>()))
            .SingleInstance();

        // The built-in markets, unscored until a price source licensed for derived use is wired in: theses
        // on them publish with mapped deadlines, and their claims stay pending (no entry is stamped).
        builder.RegisterInstance(new UsEquityResolver(UsEquityResolver.Nyse, priceSource: null)).As<IMarketResolver>();
        builder.RegisterInstance(new UsEquityResolver(UsEquityResolver.Nasdaq, priceSource: null)).As<IMarketResolver>();
        builder.RegisterInstance(new CryptoSpotResolver(priceSource: null)).As<IMarketResolver>();
        // Reference data is not stored yet (the Markets, Instruments and Contexts tables have no store), so
        // the host serves the built-in seed catalog over the same markets.
        builder.RegisterInstance(DefaultMarketCatalog.Create()).IfNotRegistered(typeof(MarketCatalog));
        builder.Register(c => new MarketRegistry(c.Resolve<IEnumerable<IMarketResolver>>())).SingleInstance();
        builder.RegisterType<MarketClaimDeadlines>().As<IClaimDeadlines>().SingleInstance().IfNotRegistered(typeof(IClaimDeadlines));
        return builder;
    }

    /// <summary>
    /// The cursor protector, its seal key HKDF-SHA256 of the challenge key under <see cref="CursorKeyPurpose"/>
    /// and its validator key under <see cref="CursorValidatorKeyPurpose"/>. Without that secret, Development
    /// uses random per-process keys and elsewhere searches that need a cursor are refused (503). Every
    /// deployment that changes the challenge key (infra/main.bicep generates one unless it is passed) makes
    /// outstanding cursors answer 410 <c>cursor_expired</c>.
    /// </summary>
    internal static CursorProtector CursorProtector(string? challengeKey, IHostEnvironment environment) =>
        new(DerivedKey(challengeKey, environment, CursorKeyPurpose), DerivedKey(challengeKey, environment, CursorValidatorKeyPurpose));

    /// <summary>
    /// A 32-byte key, HKDF-SHA256 of the challenge key under <paramref name="purpose"/>: the search cursor keys and the
    /// feedback network key (<see cref="FeedbackNetworkKeyPurpose"/>). Random in Development without the challenge key.
    /// </summary>
    internal static byte[] DerivedKey(string? challengeKey, IHostEnvironment environment, string purpose)
    {
        if (string.IsNullOrWhiteSpace(challengeKey))
        {
            return environment.IsDevelopment()
                ? RandomNumberGenerator.GetBytes(Application.Reads.CursorProtector.KeyLength)
                : throw new ServiceNotConfiguredException("Abuse:Registration:ChallengeKey is not configured; search cursors and feedback limits use keys derived from it.");
        }

        byte[] secret = Convert.FromBase64String(challengeKey);
        if (secret.Length < 32)
        {
            throw new InvalidOperationException("Abuse:Registration:ChallengeKey must be at least 32 bytes (base64).");
        }

        return HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, Application.Reads.CursorProtector.KeyLength, salt: [], info: Encoding.ASCII.GetBytes(purpose));
    }

    /// <summary>The HKDF purpose label of the search cursor seal key; never reused for another key.</summary>
    internal const string CursorKeyPurpose = "quorix/search-cursor/v1";

    /// <summary>The HKDF purpose label of the search cursor validator (ETag) key; never reused for another key.</summary>
    internal const string CursorValidatorKeyPurpose = "quorix/search-cursor-validator/v1";

    /// <summary>The HKDF purpose label of the key feedback networks are hashed under; never reused for another key.</summary>
    internal const string FeedbackNetworkKeyPurpose = "quorix/feedback-network/v1";
}
