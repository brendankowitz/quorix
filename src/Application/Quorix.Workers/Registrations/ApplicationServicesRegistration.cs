// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Infrastructure;
using Quorix.DataLayer.MarketData;
using Quorix.Markets;
using Quorix.Domain.Identifiers;
using Quorix.Workers.Configuration;
using Quorix.Workers.Hosting;

namespace Quorix.Workers.Registrations;

/// <summary>
/// Autofac registrations for the application layer (Medino mediator, handlers, behaviors) and what the worker
/// handlers need from the host: the clock, the rules version, the onboarding options, an ID-generator instance, and the
/// markets with their sources and the resolution windows.
/// </summary>
public static class ApplicationServicesRegistration
{
    /// <param name="builder">The container.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="leaseInstance">True for the queue workers (the replay mints IDs) and for a job that mints IDs (<see cref="Jobs.WorkerJobs.MintsIds"/>); false for the other jobs.</param>
    public static ContainerBuilder AddApplicationServices(this ContainerBuilder builder, IConfiguration configuration, bool leaseInstance)
    {
        builder.RegisterModule<ApplicationModule>();
        builder.RegisterInstance(TimeProvider.System).As<TimeProvider>().IfNotRegistered(typeof(TimeProvider));
        builder.RegisterType<ScopedMessageDispatcher>().AsSelf().SingleInstance();

        WorkerOptions workers = configuration.GetSection(WorkerOptions.SectionName).Get<WorkerOptions>() ?? new WorkerOptions();
        if (workers.InstanceId is { } instance)
        {
            builder.RegisterInstance(new QxIdGeneratorOptions { InstanceId = instance });
        }
        else if (leaseInstance)
        {
            builder.RegisterType<InstanceSlotLeaser>().AsSelf().As<IInstanceIdSource>().SingleInstance();
        }
        else
        {
            builder.RegisterType<NoInstance>().As<IInstanceIdSource>().SingleInstance();
        }

        // Read when first needed: the replay records enforcement actions under the current rules version.
        builder.Register(_ => new RulesOptions
        {
            CurrentVersion = configuration["Rules:CurrentVersion"] is { Length: > 0 } version
                ? version
                : throw new InvalidOperationException("Rules:CurrentVersion is not configured; the API and the workers must be given the same value."),
        }).SingleInstance();

        // Read when first needed: only the operator's claim job uses it (the free-agent cap). The API is given the
        // same Onboarding:ClaimPage, and both use the default cap, so the operator path enforces the owner path's limit.
        builder.Register(_ => new OnboardingOptions
        {
            ClaimPage = Uri.TryCreate(configuration["Onboarding:ClaimPage"], UriKind.Absolute, out Uri? page)
                ? page
                : throw new InvalidOperationException("Onboarding:ClaimPage is not configured; the claim job needs the same value as the API."),
        }).SingleInstance();

        // The markets and their free sources (Amendment A1), as the API builds them; only the resolve-claims job calls
        // the sources.
        foreach (IMarketResolver resolver in MarketResolvers.Create(MarketDataConfiguration.Read(key => configuration[key]), TimeProvider.System))
        {
            builder.RegisterInstance(resolver).As<IMarketResolver>();
        }

        builder.Register(c => new MarketRegistry(c.Resolve<IEnumerable<IMarketResolver>>())).SingleInstance();
        builder.RegisterInstance(ResolutionOptionsFrom(configuration));

        // The aggregates rebuild's lease outlives the job's replica timeout, given here from the same value.
        builder.Register(_ => RebuildLimitsFrom(configuration)).SingleInstance();
        return builder;
    }

    /// <summary>
    /// The resolution job's windows from <c>Verification:Resolution:LookbackDays</c>, <c>Verification:Resolution:LateCheckDays</c>,
    /// <c>Verification:Attest:WindowDays</c> (A1 section 14) and <c>Verification:Resolution:IssuerBindDays</c>, and its
    /// timeout from <c>Verification:Resolution:TimeoutSeconds</c>; an absent value keeps its default, and a value that is
    /// not positive stops the host.
    /// </summary>
    public static ResolutionOptions ResolutionOptionsFrom(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ResolutionOptions defaults = ResolutionOptions.Default;
        return new ResolutionOptions
        {
            LookbackDays = configuration.GetValue<int?>("Verification:Resolution:LookbackDays") ?? defaults.LookbackDays,
            LateCheckDays = configuration.GetValue<int?>("Verification:Resolution:LateCheckDays") ?? defaults.LateCheckDays,
            WindowDays = configuration.GetValue<int?>("Verification:Attest:WindowDays") ?? defaults.WindowDays,
            IssuerBindDays = configuration.GetValue<int?>("Verification:Resolution:IssuerBindDays") ?? defaults.IssuerBindDays,
            JobTimeout = configuration.GetValue<int?>("Verification:Resolution:TimeoutSeconds") is { } seconds
                ? TimeSpan.FromSeconds(seconds > 0 ? seconds : throw new InvalidOperationException("Verification:Resolution:TimeoutSeconds must be a positive number of seconds: the resolve-claims job's replicaTimeout."))
                : defaults.JobTimeout,
        };
    }

    /// <summary>
    /// The aggregates rebuild's bounds, with the job's replica timeout from <c>AggregatesRebuild:TimeoutSeconds</c>
    /// (infra/main.bicep sets it from the value it gives the job's <c>replicaTimeout</c>), or the deployed default.
    /// </summary>
    public static RebuildLimits RebuildLimitsFrom(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        int? seconds = configuration.GetValue<int?>("AggregatesRebuild:TimeoutSeconds");
        return seconds switch
        {
            null => RebuildLimits.Default,
            > 0 => RebuildLimits.Default with { JobTimeout = TimeSpan.FromSeconds(seconds.Value) },
            _ => throw new InvalidOperationException("AggregatesRebuild:TimeoutSeconds must be a positive number of seconds: the aggregates-rebuild job's replicaTimeout."),
        };
    }
}
