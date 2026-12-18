// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Autofac.Extensions.DependencyInjection;
using Quorix.Api;
using Quorix.Api.Registrations;
using Quorix.ServiceDefaults;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
builder.Host.ConfigureContainer<ContainerBuilder>(container => container.AddApplicationServices());

WebApplication app = builder.Build();

app.MapDefaultEndpoints();
app.MapGet("/health", () => TypedResults.Ok(new HealthResponse(HealthResponse.ServiceName, "ok")))
    .WithName("Health");

app.Run();

// Exposes the entry point to WebApplicationFactory in Quorix.Api.Tests.
public partial class Program;
