// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Infrastructure;

namespace Quorix.Workers.Registrations;

/// <summary>Autofac registrations for the application layer (Medino mediator, handlers, behaviors).</summary>
internal static class ApplicationServicesRegistration
{
    public static ContainerBuilder AddApplicationServices(this ContainerBuilder builder)
    {
        builder.RegisterModule<ApplicationModule>();
        return builder;
    }
}
