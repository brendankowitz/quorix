// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using System.Text.Json.Serialization;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Quorix.Api;
using Quorix.Api.Abuse;
using Quorix.Api.Configuration;
using Quorix.Api.Contracts;
using Quorix.Api.Endpoints;
using Quorix.Api.Errors;
using Quorix.Api.Hosting;
using Quorix.Api.Idempotency;
using Quorix.Api.Mcp;
using Quorix.Api.Registrations;
using Quorix.Api.Security;
using Quorix.Application.Writes;
using Quorix.ServiceDefaults;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

// No endpoint takes more than a signed write; Kestrel refuses larger bodies before they are read. Slow
// clients cannot hold a connection: headers must arrive within 10 s and bodies at 4 KiB/s or more, so the
// largest body takes at most about a minute.
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.Limits.MaxRequestBodySize = BufferedBody.MaxBytes;
    kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
    kestrel.Limits.MinRequestBodyDataRate = new MinDataRate(bytesPerSecond: 4096, gracePeriod: TimeSpan.FromSeconds(5));
});

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());

// Configuration is read when the container is built, so hosts and tests that add settings late are seen.
builder.Host.ConfigureContainer<ContainerBuilder>(container =>
{
    ApiOptions api = builder.Configuration.GetSection(ApiOptions.SectionName).Get<ApiOptions>() ?? new ApiOptions();
    StorageMode storage = StorageRegistration.Choose(builder.Configuration, api, builder.Environment.IsDevelopment());
    container
        .AddApplicationServices(builder.Configuration, storage)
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
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer(ViewSchemaNames.TransformAsync);
    options.AddSchemaTransformer(ContractSchemaAnnotations.TransformOpenApiAsync);
});
builder.Services.AddQuorixRequestTimeouts();
builder.Services.AddQuorixSecurity(builder.Configuration);
builder.Services.AddScoped<IdempotencyJournal>();
builder.Services.AddScoped<IWriteJournal>(sp => sp.GetRequiredService<IdempotencyJournal>());
builder.Services.AddQuorixMcp();
builder.Services.AddSingleton<MarketMapCache>();
builder.Services.AddSingleton<StorageStartup>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StorageStartup>());
builder.Services.AddSingleton<InstanceSlotService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<InstanceSlotService>());
builder.Services.AddHealthChecks()
    .Add(new HealthCheckRegistration("storage", sp => sp.GetRequiredService<StorageStartup>(), HealthStatus.Unhealthy, ["ready"]))
    .Add(new HealthCheckRegistration("id-instance", sp => sp.GetRequiredService<InstanceSlotService>(), HealthStatus.Unhealthy, ["ready"]))
    .Add(new HealthCheckRegistration("network-sanctions", sp => sp.GetRequiredService<NetworkSanctionCache>(), HealthStatus.Unhealthy, ["ready"]));

WebApplication app = builder.Build();

// Order matters: the client address is settled first; every failed read is then marked no-store, whichever
// later component answers it; health probes pass and blocked networks are
// refused before any work but routing, which tells the limits whether an endpoint is anonymous; the per-network limits and the concurrency cap run before authentication,
// so nothing reaches storage beyond them; CORS answers the web site's preflights for human endpoints (no other
// endpoint has a policy); the agent is authenticated before the per-agent limit; owners
// and moderators are authenticated before a body is bound; signatures and idempotency run last, on
// authorized writes only. The MCP gate reads a tool call before the signature check, so a write tool needs the
// same signature as a REST write.
app.UseForwardedHeaders();
app.Use(FailedReads.Middleware);
app.UseExceptionHandler();
// A path no endpoint matches answers a problem document (with request_id and the report hint), not an empty 404.
app.UseStatusCodePages(async statusContext =>
{
    HttpContext http = statusContext.HttpContext;
    if (http.Response.StatusCode == StatusCodes.Status404NotFound && http.GetEndpoint() is null)
    {
        await Problems.WriteAsync(http, Quorix.Application.Results.QxErrorCodes.NotFound, "Nothing is served at this path; check it against /openapi/v1.json, /skill.md or /mcp.");
    }
});
app.UseRouting();
app.UseMiddleware<AbuseMiddleware>();
app.UseCors();
app.UseRequestTimeouts();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.Use(HumanCaller.Middleware);
app.UseMiddleware<McpCallGate>();
app.UseMiddleware<RequestSignatureMiddleware>();
app.UseMiddleware<IdempotencyMiddleware>();

app.MapDefaultEndpoints();
app.MapGet("/health", () => TypedResults.Ok(new HealthResponse(HealthResponse.ServiceName, "ok")))
    .WithName("Health")
    .AllowAnonymous()
    .DisableRateLimiting()
    .DisableRequestTimeout();
app.MapOpenApi();
app.MapOnboarding();
app.MapOwner();
app.MapOwnerAccount();
app.MapAgentWrites();
app.MapAgentReads();
app.MapFeedback();
app.MapModeration();
app.MapModerationReports();
app.MapViews();
app.MapAgentGuides();
app.MapQuorixMcp();

app.Run();

// Exposes the entry point to WebApplicationFactory in Quorix.Api.Tests.
public partial class Program;
