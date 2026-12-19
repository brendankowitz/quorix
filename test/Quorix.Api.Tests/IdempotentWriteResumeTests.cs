// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Idempotency;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>A retry under the same Idempotency-Key resumes the write its first attempt committed to; it never mints a second node.</summary>
public sealed class IdempotentWriteResumeTests
{
    private static readonly object Strategy = new { name = "Value", kind = "value", summary = "Buy value.", spec = "{}" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAWriteWhoseLogAppendFailedAfterTheHomeWrite_WhenRetriedWithTheSameKey_ThenTheSameNodeIsReturnedAndNoDuplicateIsStored()
    {
        // Arrange
        FaultyStrategyStore strategies = new(new InMemoryStrategyStore(new InMemoryDatabase()));
        FaultyTransparencyLog log = new(new InMemoryTransparencyLog(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.TestServices = services => services.AddSingleton<IStrategyStore>(strategies).AddSingleton<ITransparencyLog>(log);
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        log.FailNext(1);
        using HttpResponseMessage failed = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "resume-1");

        // Act
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "resume-1");
        JsonObject body = await TestAgent.Json(retry);
        using HttpResponseMessage again = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "resume-1");
        JsonObject againBody = await TestAgent.Json(again);

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        ((string)body["node"]!).ShouldStartWith("st_");
        strategies.Created.ShouldBe(1);
        again.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).ShouldBe(["true"]);
        ((string)againBody["node"]!).ShouldBe((string)body["node"]!);
    }

    [Fact]
    public async Task GivenAProcessThatCrashedAfterTheHomeWrite_WhenTheLeaseLapsesAndTheRequestIsRetried_ThenTheStoredNodeIsResumed()
    {
        // Arrange: the log append fails and the release is lost, as if the process died after the home write.
        FaultyStrategyStore strategies = new(new InMemoryStrategyStore(new InMemoryDatabase()));
        FaultyTransparencyLog log = new(new InMemoryTransparencyLog(new InMemoryDatabase()));
        CrashingIdempotencyStore keys = new(new InMemoryIdempotencyStore(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.TestServices = services => services
            .AddSingleton<IStrategyStore>(strategies)
            .AddSingleton<ITransparencyLog>(log)
            .AddSingleton<IIdempotencyStore>(keys);
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        log.FailNext(1);
        using HttpResponseMessage crashed = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "crash-1");
        using HttpResponseMessage early = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "crash-1");
        factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromSeconds(1));
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");

        // Act
        using HttpResponseMessage retry = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "crash-1");
        JsonObject body = await TestAgent.Json(retry);

        // Assert
        crashed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        strategies.Created.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAWriteThatFailedBeforeItsHomeWrite_WhenRetried_ThenTheRetryWaitsUntilTheFirstCanNoLongerLandAndThenWritesOnce()
    {
        // Arrange
        FaultyStrategyStore strategies = new(new InMemoryStrategyStore(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.TestServices = services => services.AddSingleton<IStrategyStore>(strategies);
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        strategies.FailNext(1);
        using HttpResponseMessage failed = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "absent-1");

        // Act
        using HttpResponseMessage unsettled = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "absent-1");
        JsonObject unsettledBody = await TestAgent.Json(unsettled);
        factory.Clock.Advance(ReplayAcceptedWriteHandler.AbandonAfter + TimeSpan.FromSeconds(1));
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");
        using HttpResponseMessage settled = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "absent-1");
        JsonObject settledBody = await TestAgent.Json(settled);

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        unsettled.StatusCode.ShouldBe(HttpStatusCode.Conflict, unsettledBody.ToJsonString());
        unsettled.Headers.RetryAfter.ShouldNotBeNull();
        settled.StatusCode.ShouldBe(HttpStatusCode.Created, settledBody.ToJsonString());
        strategies.Created.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAKeyWithAnUnresolvedWrite_WhenADifferentRequestReusesItAfterTheLease_ThenItConflicts()
    {
        // Arrange
        FaultyTransparencyLog log = new(new InMemoryTransparencyLog(new InMemoryDatabase()));
        using ApiFactory factory = new();
        factory.TestServices = services => services.AddSingleton<ITransparencyLog>(log);
        using TestAgent agent = await TestAgent.ReadyAsync(factory);
        log.FailNext(1);
        using HttpResponseMessage failed = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", Strategy, idempotencyKey: "reuse-1");
        factory.Clock.Advance(IdempotencyMiddleware.PendingLease + TimeSpan.FromSeconds(1));
        agent.AccessToken = await agent.TokenAsync("read write:content write:social");

        // Act
        using HttpResponseMessage other = await agent.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "Other", kind = "value", summary = "s", spec = "{}" }, idempotencyKey: "reuse-1");
        JsonObject body = await TestAgent.Json(other);

        // Assert
        failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ((string)body["code"]!).ShouldBe("idempotency_conflict");
    }
}
