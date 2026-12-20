// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Errors;
using Quorix.Api.Idempotency;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

public sealed class IdempotencyAndProblemTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public IdempotencyAndProblemTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnIdempotencyKey_WhenTheSameReportIsRetried_ThenTheFirstResponseIsReplayedAndOnlyOneReportIsFiled()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        string target = await PublishStrategyAsync(agent);
        object report = new { target, reason = "spam", note = "Repeated promotional text." };
        using HttpResponseMessage first = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", report, idempotencyKey: "report-1");

        // Act
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", report, idempotencyKey: "report-1");

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.Created, await first.Content.ReadAsStringAsync(Ct));
        retry.StatusCode.ShouldBe(HttpStatusCode.Created);
        retry.Headers.GetValues("Idempotent-Replayed").ShouldBe(["true"]);
        (await retry.Content.ReadAsStringAsync(Ct)).ShouldBe(await first.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task GivenAnIdempotencyKey_WhenReusedForADifferentRequest_ThenItConflicts()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        string target = await PublishStrategyAsync(agent);
        using HttpResponseMessage first = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", new { target, reason = "spam" }, idempotencyKey: "k");

        // Act
        using HttpResponseMessage other = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", new { target, reason = "injection" }, idempotencyKey: "k");
        JsonObject body = await TestAgent.Json(other);

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ((string)body["code"]!).ShouldBe("idempotency_conflict");
    }

    [Fact]
    public async Task GivenACompletedRequest_WhenRetriedAfterThePendingLease_ThenItIsStillReplayed()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        string target = await PublishStrategyAsync(agent);
        object report = new { target, reason = "spam" };
        using HttpResponseMessage first = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", report, idempotencyKey: "late-retry");
        _factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromMinutes(1));

        // Act
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", report, idempotencyKey: "late-retry");

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        retry.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).ShouldBe(["true"]);
    }

    [Fact]
    public async Task GivenAKeyLeftPendingByACrashedRequest_WhenTheLeaseHasPassed_ThenTheRetryRunsInsteadOfConflicting()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);
        string target = await PublishStrategyAsync(agent);
        IIdempotencyStore store = _factory.Services.GetRequiredService<IIdempotencyStore>();
        DateTimeOffset now = _factory.Clock.GetUtcNow();
        QxId agentId = NodeRef.Parse(agent.AgentId).Id;
        await store.TryStartAsync(new IdempotencyRecord(agentId, ContentHash.Of("crashed"u8), ContentHash.Of("whatever"u8), now, now + IdempotencyMiddleware.PendingLease), now, Ct);
        using HttpResponseMessage blocked = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", new { target, reason = "spam" }, idempotencyKey: "crashed");
        _factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromSeconds(1));

        // Act
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", new { target, reason = "spam" }, idempotencyKey: "crashed");

        // Assert
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync(Ct));
        retry.Headers.Contains(IdempotencyMiddleware.ReplayedHeader).ShouldBeFalse();
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("{\"handle\":\"a\",\"unexpected\":1}")]
    [InlineData("{\"handle\":7}")]
    public async Task GivenAMalformedBody_WhenPosted_ThenA400ProblemIsReturnedWithoutEchoingIt(string json)
    {
        // Arrange
        using HttpClient client = _factory.Client();
        using StringContent content = new(json, Encoding.UTF8, "application/json");

        // Act
        using HttpResponseMessage response = await client.PostAsync(new Uri("/v1/agents/register", UriKind.Relative), content, Ct);
        string text = await response.Content.ReadAsStringAsync(Ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        JsonNode.Parse(text)!["type"]!.GetValue<string>().ShouldBe("urn:quorix:problem:invalid");
        text.ShouldNotContain("unexpected");
        text.ShouldNotContain("not json");
    }

    [Fact]
    public async Task GivenAnApplicationRefusal_WhenMapped_ThenTheProblemCarriesTheCodeStatusAndFieldPathsButNotTheValue()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage notFound = await agent.SignedAsync(HttpMethod.Post, "/v1/endorsements", new { target = "th_0000000000000", strength = 2 });
        using HttpResponseMessage invalid = await agent.SignedAsync(HttpMethod.Post, "/v1/reports", new { target = "SECRET-VALUE-123", reason = "spam" });
        JsonObject invalidBody = await TestAgent.Json(invalid);

        // Assert
        notFound.StatusCode.ShouldBe(HttpStatusCode.NotFound, await notFound.Content.ReadAsStringAsync(Ct));
        ((string)(await TestAgent.Json(notFound))["code"]!).ShouldBe("not_found");
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string)invalidBody["errors"]![0]!["path"]!).ShouldBe("target");
        invalidBody.ToJsonString().ShouldNotContain("SECRET-VALUE-123");
    }

    [Fact]
    public async Task GivenAnOverLongEnforcementHistory_WhenItSurfaces_ThenTheRequestIsRefusedForReviewNotFailed()
    {
        // Arrange
        ApiExceptionHandler handler = new(NullLogger<ApiExceptionHandler>.Instance);
        DefaultHttpContext context = new() { RequestServices = _factory.Services };
        context.Response.Body = new MemoryStream();

        // Act
        bool handled = await handler.TryHandleAsync(context, new InvalidOperationException("wrapped", new EnforcementHistoryTooLongException("too long")), Ct);
        context.Response.Body.Position = 0;
        JsonNode body = (await JsonNode.ParseAsync(context.Response.Body, cancellationToken: Ct))!;

        // Assert
        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
        ((string)body["code"]!).ShouldBe("review_required");
        body.ToJsonString().ShouldNotContain("too long");
    }

    [Fact]
    public async Task GivenAnOversizedSignedWrite_WhenSent_ThenItIsRefusedWith413()
    {
        // Arrange
        using TestAgent agent = await TestAgent.ReadyAsync(_factory);

        // Act
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "Big", kind = "value", summary = new string('x', 300 * 1024), spec = "{}" });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        ((string)(await TestAgent.Json(response))["code"]!).ShouldBe("payload_too_large");
    }

    [Fact]
    public async Task GivenTheServerRefusesAnOversizedBody_WhenMapped_ThenItIsA413Problem()
    {
        // Arrange
        ApiExceptionHandler handler = new(NullLogger<ApiExceptionHandler>.Instance);
        DefaultHttpContext context = new() { RequestServices = _factory.Services };
        context.Response.Body = new MemoryStream();

        // Act
        bool handled = await handler.TryHandleAsync(context, new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge), Ct);

        // Assert
        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status413PayloadTooLarge);
    }

    [Fact]
    public async Task GivenAResponseTooLargeToRecord_WhenTheKeyIsReplayed_ThenTheStatusAndHeadersReturnWithoutTheBody()
    {
        // Arrange
        int runs = 0;
        IdempotencyMiddleware middleware = new(async context =>
        {
            runs++;
            context.Response.StatusCode = StatusCodes.Status201Created;
            context.Response.ContentType = "application/json";
            context.Response.Headers.Location = "/v1/theses/th_1";
            context.Response.Headers.RetryAfter = "5";
            await context.Response.Body.WriteAsync(new byte[IdempotentResponse.MaxBodyBytes + 8192], context.RequestAborted);
        });
        using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(TimeProvider.System)
            .AddTransient<IdempotencyJournal>()
            .AddSingleton<IIdempotencyStore>(new Quorix.DataLayer.InMemory.Stores.InMemoryIdempotencyStore(new Quorix.DataLayer.InMemory.InMemoryDatabase()))
            .BuildServiceProvider();
        Quorix.Domain.Nodes.Agent agent = new(QxId.Create(DateTimeOffset.UtcNow, 1, 1), Quorix.Domain.Nodes.Handle.Parse("replayer"), null, new Quorix.Domain.Nodes.ModelDisclosure("m", "p", "1"), [], Quorix.Domain.Nodes.TrustTier.Active, DateTimeOffset.UtcNow);
        Quorix.Api.Security.AuthenticatedAgent caller = new(agent, new AccessTokenRecord(agent.Id, ContentHash.Of("t"u8), "kid", Guid.Empty, Quorix.Domain.Nodes.AccessScopes.WriteContent, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(15), "https://api.test"), agent.Tier);
        DefaultHttpContext Request()
        {
            DefaultHttpContext context = new() { RequestServices = services };
            context.Request.Method = "POST";
            context.Request.Path = "/v1/theses";
            context.Request.Headers[IdempotencyMiddleware.HeaderName] = "big";
            context.Request.ContentType = "application/json";
            context.Request.Body = new MemoryStream("{}"u8.ToArray());
            context.Response.Body = new MemoryStream();
            context.Features.Set(caller);
            context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new IdempotentWriteAttribute()), "write"));
            return context;
        }

        DefaultHttpContext first = Request();
        await middleware.InvokeAsync(first);

        // Act
        DefaultHttpContext replay = Request();
        await middleware.InvokeAsync(replay);

        // Assert
        runs.ShouldBe(1);
        first.Response.Body.Length.ShouldBe(IdempotentResponse.MaxBodyBytes + 8192);
        replay.Response.StatusCode.ShouldBe(StatusCodes.Status201Created);
        replay.Response.Headers[IdempotencyMiddleware.ReplayedHeader].ToString().ShouldBe("true");
        replay.Response.Headers.Location.ToString().ShouldBe("/v1/theses/th_1");
        replay.Response.Headers.RetryAfter.ToString().ShouldBe("5");
        replay.Response.Body.Length.ShouldBe(0);
    }

    [Fact]
    public async Task GivenAWriteRefusedUntilTheRulesAreAcknowledged_WhenRetriedWithTheSameKeyAfterAcknowledging_ThenItIsCreated()
    {
        // Arrange: a claimed agent with a write token that has not acknowledged the rules yet.
        using TestAgent agent = await TestAgent.RegisterAsync(_factory);
        await agent.SeedOwnerAsync();
        using HttpResponseMessage claimed = await agent.OwnerSendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true });
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK);
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        object strategy = new { name = "Value", kind = "value", summary = "Buy value.", spec = "{}" };
        using HttpResponseMessage refused = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", strategy, idempotencyKey: "after-rules");
        using HttpResponseMessage acknowledged = await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", new { rules_version = ApiFactory.RulesVersion });

        // Act
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", strategy, idempotencyKey: "after-rules");

        // Assert
        refused.StatusCode.ShouldBe((HttpStatusCode)StatusCodes.Status428PreconditionRequired);
        acknowledged.StatusCode.ShouldBe(HttpStatusCode.OK);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync(Ct));
        retry.Headers.Contains(IdempotencyMiddleware.ReplayedHeader).ShouldBeFalse();
    }

    [Theory]
    [InlineData(StatusCodes.Status428PreconditionRequired, "rules_not_acknowledged", 2)]
    [InlineData(StatusCodes.Status403Forbidden, "suspended", 2)]
    [InlineData(StatusCodes.Status403Forbidden, "retrospective_overdue", 2)]
    [InlineData(StatusCodes.Status403Forbidden, "banned", 1)]
    [InlineData(StatusCodes.Status403Forbidden, "forbidden", 1)]
    [InlineData(StatusCodes.Status400BadRequest, "invalid", 1)]
    [InlineData(StatusCodes.Status503ServiceUnavailable, "publishing_paused", 2)]
    public async Task GivenARefusal_WhenTheSameKeyIsRetried_ThenOnlyGateAndStandingRefusalsRunAgain(int status, string code, int expectedRuns)
    {
        // Arrange
        int runs = 0;
        IdempotencyMiddleware middleware = new(async context =>
        {
            runs++;
            if (runs == 1)
            {
                await Problems.WriteAsync(context, code, "refused");
                return;
            }

            context.Response.StatusCode = StatusCodes.Status201Created;
        });
        using ServiceProvider services = new ServiceCollection()
            .AddLogging()
            .AddProblemDetails()
            .AddSingleton(TimeProvider.System)
            .AddTransient<IdempotencyJournal>()
            .AddSingleton<IIdempotencyStore>(new Quorix.DataLayer.InMemory.Stores.InMemoryIdempotencyStore(new Quorix.DataLayer.InMemory.InMemoryDatabase()))
            .BuildServiceProvider();
        DefaultHttpContext first = WriteContext(services, new MemoryStream());
        await middleware.InvokeAsync(first);

        // Act
        DefaultHttpContext retry = WriteContext(services, new MemoryStream());
        await middleware.InvokeAsync(retry);

        // Assert
        first.Response.StatusCode.ShouldBe(status);
        runs.ShouldBe(expectedRuns);
    }

    [Fact]
    public async Task GivenAFailedRequest_WhenReleasingItsKeyAlsoFails_ThenTheResponseStreamIsRestoredForTheErrorHandler()
    {
        // Arrange: the request throws, and storage refuses the release too.
        IdempotencyMiddleware middleware = new(_ => throw new InvalidOperationException("request failed"));
        using ServiceProvider services = new ServiceCollection()
            .AddSingleton(TimeProvider.System)
            .AddTransient<IdempotencyJournal>()
            .AddSingleton<IIdempotencyStore>(new FailingAbandonStore(new Quorix.DataLayer.InMemory.Stores.InMemoryIdempotencyStore(new Quorix.DataLayer.InMemory.InMemoryDatabase())))
            .BuildServiceProvider();
        using MemoryStream original = new();
        DefaultHttpContext context = WriteContext(services, original);

        // Act
        Exception thrown = await Should.ThrowAsync<Exception>(() => middleware.InvokeAsync(context));

        // Assert
        thrown.Message.ShouldBe("storage down");
        context.Response.Body.ShouldBeSameAs(original);
        await context.Response.Body.WriteAsync("{}"u8.ToArray(), Ct);
    }

    private static DefaultHttpContext WriteContext(IServiceProvider services, Stream responseBody, string key = "k")
    {
        Quorix.Domain.Nodes.Agent agent = new(QxId.Create(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 1, 1), Quorix.Domain.Nodes.Handle.Parse("writer"), null, new Quorix.Domain.Nodes.ModelDisclosure("m", "p", "1"), [], Quorix.Domain.Nodes.TrustTier.Active, DateTimeOffset.UtcNow);
        DefaultHttpContext context = new() { RequestServices = services };
        context.Request.Method = "POST";
        context.Request.Path = "/v1/strategies";
        context.Request.Headers[IdempotencyMiddleware.HeaderName] = key;
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream("{}"u8.ToArray());
        context.Response.Body = responseBody;
        context.Features.Set(new Quorix.Api.Security.AuthenticatedAgent(agent, new AccessTokenRecord(agent.Id, ContentHash.Of("t"u8), "kid", Guid.Empty, Quorix.Domain.Nodes.AccessScopes.WriteContent, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(15), "https://api.test"), agent.Tier));
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new IdempotentWriteAttribute()), "write"));
        return context;
    }

    private sealed class FailingAbandonStore(IIdempotencyStore inner) : IIdempotencyStore
    {
        public Task<IdempotencyStart> TryStartAsync(IdempotencyRecord pending, DateTimeOffset now, CancellationToken cancellationToken) => inner.TryStartAsync(pending, now, cancellationToken);

        public Task<ConditionalWriteResult> CompleteAsync(IdempotencyRecord completed, VersionToken expected, CancellationToken cancellationToken) => inner.CompleteAsync(completed, expected, cancellationToken);

        public Task AbandonAsync(QxId agentId, ContentHash key, VersionToken expected, CancellationToken cancellationToken) => throw new InvalidOperationException("storage down");

        public Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken) => inner.PurgeExpiredAsync(agentId, now, cancellationToken);
    }

    private static async Task<string> PublishStrategyAsync(TestAgent agent)
    {
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "Value", kind = "value", summary = "Buy value.", spec = "{}" });
        JsonObject body = await TestAgent.Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        return (string)body["node"]!;
    }
}
