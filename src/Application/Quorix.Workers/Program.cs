// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac.Extensions.DependencyInjection;
using Quorix.ServiceDefaults;
using Quorix.Workers.Registrations;

// The projection, resolution and scoring workers are registered here as they are built.
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.AddServiceDefaults();

builder.ConfigureContainer(new AutofacServiceProviderFactory(), container => container.AddApplicationServices());

using IHost host = builder.Build();
await host.RunAsync();
