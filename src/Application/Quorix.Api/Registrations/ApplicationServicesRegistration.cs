// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;
using Quorix.Application.Configuration;
using Quorix.Application.Infrastructure;
using Quorix.Application.Markets;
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
}
