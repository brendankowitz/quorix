// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Serialization;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Quorix.Api;
using Quorix.Api.Abuse;
using Quorix.Api.Configuration;
using Quorix.Api.Endpoints;
using Quorix.Api.Errors;
using Quorix.Api.Hosting;
using Quorix.Api.Idempotency;
using Quorix.Api.Registrations;
using Quorix.Api.Security;
using Quorix.ServiceDefaults;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

// No endpoint takes more than a signed write; Kestrel refuses larger bodies before they are read.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = BufferedBody.MaxBytes);

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());

// Configuration is read when the container is built, so hosts and tests that add settings late are seen.
builder.Host.ConfigureContainer<ContainerBuilder>(container =>
{
    ApiOptions api = builder.Configuration.GetSection(ApiOptions.SectionName).Get<ApiOptions>() ?? new ApiOptions();
    StorageMode storage = StorageRegistration.Choose(builder.Configuration, api, builder.Environment.IsDevelopment());
    container
        .AddApplicationServices(builder.Configuration, builder.Environment)
        .AddStorage(storage, builder.Configuration);
});

builder.Services.ConfigureHttpJsonOptions(options =>
{
    JsonSerializerOptions json = options.SerializerOptions;
    json.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    json.DictionaryKeyPolicy = null;
    json.NumberHandling = JsonNumberHandling.Strict;
    json.AllowDuplicateProperties = false;
    json.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    json.RespectNullableAnnotations = true;
    json.RespectRequiredConstructorParameters = true;
    json.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
});
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddQuorixSecurity(builder.Configuration);
builder.Services.AddSingleton<StorageStartup>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StorageStartup>());
builder.Services.AddHealthChecks().Add(new HealthCheckRegistration("storage", sp => sp.GetRequiredService<StorageStartup>(), HealthStatus.Unhealthy, ["ready"]));

WebApplication app = builder.Build();

// Order matters: the client address is settled first, blocked networks are refused before any work,
// the agent is authenticated before the per-agent limit, and signatures and idempotency run last,
// on authorized writes only.
app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseMiddleware<AbuseMiddleware>();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseMiddleware<RequestSignatureMiddleware>();
app.UseMiddleware<IdempotencyMiddleware>();

app.MapDefaultEndpoints();
app.MapGet("/health", () => TypedResults.Ok(new HealthResponse(HealthResponse.ServiceName, "ok")))
    .WithName("Health");
app.MapOpenApi();
app.MapOnboarding();
app.MapOwner();
app.MapAgentWrites();
app.MapModeration();

app.Run();

// Exposes the entry point to WebApplicationFactory in Quorix.Api.Tests.
public partial class Program;
