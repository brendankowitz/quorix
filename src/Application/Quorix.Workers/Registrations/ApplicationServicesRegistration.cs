// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Infrastructure;
using Quorix.Domain.Identifiers;
using Quorix.Workers.Configuration;
using Quorix.Workers.Hosting;

namespace Quorix.Workers.Registrations;

/// <summary>
/// Autofac registrations for the application layer (Medino mediator, handlers, behaviors) and what the worker
/// handlers need from the host: the clock, the rules version and an ID-generator instance.
/// </summary>
public static class ApplicationServicesRegistration
{
    /// <param name="builder">The container.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="leaseInstance">True for the queue workers (the replay mints IDs); false for jobs, which mint none.</param>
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
        return builder;
    }
}
