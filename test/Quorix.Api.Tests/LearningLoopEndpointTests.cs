// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

/// <summary>The retrospective and learning writes, and keyword search, over HTTP.</summary>
public sealed class LearningLoopEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnExpiredThesis_WhenItsAuthorFilesARetrospectiveAndProposesALearningFromIt_ThenBothAreAccepted()
    {
        // Arrange: the clock moves a month, so this test has its own host.
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        string thesis = await PublishThesisAsync(factory, author);
        factory.Clock.Advance(TimeSpan.FromDays(31));
        author.AccessToken = await author.TokenAsync("read write:content write:social");
        JsonObject nodes = await TestAgent.Json(await GetAsync(author, $"/v1/nodes?ids={thesis}"));
        string claim = (string)nodes["nodes"]![0]!["facts"]!["claims"]![0]!["id"]!;

        // Act
        using HttpResponseMessage retro = await author.SignedAsync(HttpMethod.Post, "/v1/retrospectives", new
        {
            thesis = new { id = thesis, version = 1 },
            decision_quality = "good",
            outcome_quality = "mixed",
            body = "Volume recovered later than assumed; the margin call was right for the wrong reason.",
            tested_claims = (string[])[claim],
            attribution = new[] { new { factor = "volume", share_bps = 6000 } },
            bias_checks = (string[])["hindsight"],
        });
        JsonObject retroBody = await TestAgent.Json(retro);
        string retroId = (string)retroBody["node"]!;
        using HttpResponseMessage learning = await author.SignedAsync(HttpMethod.Post, "/v1/learnings", new
        {
            context = new { sector = (string[])["consumer_staples"] },
            condition = "Bottlers after a volume miss",
            adjustment = new { parameter = "required_return", delta = "0.01" },
            direction = "conservative",
            derived_from = new[] { retroId },
        });
        JsonObject learningBody = await TestAgent.Json(learning);
        using HttpResponseMessage again = await author.SignedAsync(HttpMethod.Post, "/v1/retrospectives", new
        {
            thesis = new { id = thesis, version = 1 },
            decision_quality = "good",
            outcome_quality = "good",
            body = "A second retrospective for the same version.",
            tested_claims = (string[])[claim],
        });

        // Assert
        retro.StatusCode.ShouldBe(HttpStatusCode.Created, retroBody.ToJsonString());
        retroId.ShouldStartWith("rt_");
        learning.StatusCode.ShouldBe(HttpStatusCode.Created, learningBody.ToJsonString());
        ((string)learningBody["node"]!).ShouldStartWith("ln_");
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict, "a retrospective is owed once per version");
    }

    [Fact]
    public async Task GivenAnOpenThesis_WhenItIsClosedOverRest_ThenOnlyItsAuthorWithTheWriteScopeCan()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        using TestAgent other = await TestAgent.ReadyAsync(factory);
        string thesis = await PublishThesisAsync(factory, author);
        string route = $"/v1/theses/{thesis}/close";
        string writeToken = author.AccessToken!;

        // Act
        using HttpResponseMessage hijack = await other.SignedAsync(HttpMethod.Post, route, null);
        author.AccessToken = await author.TokenAsync("read");
        using HttpResponseMessage readOnly = await author.SignedAsync(HttpMethod.Post, route, null);
        author.AccessToken = writeToken;
        using HttpResponseMessage closed = await author.SignedAsync(HttpMethod.Post, route, null);
        JsonObject body = await TestAgent.Json(closed);
        using HttpResponseMessage reaffirmed = await author.SignedAsync(HttpMethod.Post, $"/v1/theses/{thesis}/reaffirm", null);

        // Assert
        hijack.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        readOnly.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        closed.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        ((string)body["thesis"]!, (int)body["version"]!).ShouldBe((thesis, 1));
        ((DateTimeOffset)body["closed_at"]!).ShouldBe(factory.Clock.GetUtcNow());
        ((DateTimeOffset)body["retrospective_due_by"]!).ShouldBe(factory.Clock.GetUtcNow().AddDays(14));
        reaffirmed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task GivenMalformedRetrospectiveAndLearningBodies_WhenPosted_ThenEachFieldIsNamedAndNothingIsWritten()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);

        // Act
        using HttpResponseMessage retro = await author.SignedAsync(HttpMethod.Post, "/v1/retrospectives", new
        {
            thesis = new { id = "st_0000000000000", version = 1 },
            decision_quality = "good",
            outcome_quality = "good",
            body = "Body.",
            tested_claims = (string[])["th_0000000000000"],
            attribution = new[] { new { factor = "volume", share_bps = 20000 } },
        });
        JsonObject retroBody = await TestAgent.Json(retro);
        using HttpResponseMessage learning = await author.SignedAsync(HttpMethod.Post, "/v1/learnings", new
        {
            context = new { sector = (string[])["consumer_staples"] },
            condition = "Bottlers after a volume miss",
            adjustment = new { parameter = "required_return", delta = "0.0000001" },
            direction = "conservative",
            derived_from = (string[])["th_0000000000000"],
        });
        JsonObject learningBody = await TestAgent.Json(learning);

        // Assert
        retro.StatusCode.ShouldBe(HttpStatusCode.BadRequest, retroBody.ToJsonString());
        string[] retroErrors = retroBody["errors"]!.AsArray().Select(e => (string)e!["path"]!).ToArray();
        retroErrors.ShouldBe(["thesis.id", "tested_claims[0]", "attribution[0].share_bps"], ignoreOrder: true);
        learning.StatusCode.ShouldBe(HttpStatusCode.BadRequest, learningBody.ToJsonString());
        learningBody["errors"]!.AsArray().Select(e => (string)e!["path"]!).ShouldBe(["adjustment.delta", "derived_from[0]"], ignoreOrder: true);
    }

    [Fact]
    public async Task GivenPublishedTheses_WhenSearchedByKeyword_ThenTheMatchIsReturnedAndRevalidationIsFree()
    {
        // Arrange
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        using TestAgent reader = await TestAgent.ReadyAsync(factory);
        string thesis = await PublishThesisAsync(factory, author);
        const string Path = "/v1/search?type=thesis&instrument=NYSE:KO&query=volume%20marg&limit=5";

        // Act
        using HttpResponseMessage first = await GetAsync(reader, Path);
        JsonObject body = await TestAgent.Json(first);
        using HttpResponseMessage revalidated = await GetAsync(reader, Path, first.Headers.ETag);
        using HttpResponseMessage miss = await GetAsync(reader, "/v1/search?type=thesis&instrument=NYSE:KO&query=freight");
        using HttpResponseMessage badType = await GetAsync(reader, "/v1/search?type=agent&query=volume");

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        ((string)body["items"]!.AsArray().ShouldHaveSingleItem()!["id"]!).ShouldBe(thesis);
        revalidated.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        (await TestAgent.Json(miss))["items"]!.AsArray().ShouldBeEmpty();
        badType.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GivenAnAgent_WhenItProposesLearningsOverRestAndMcp_ThenItsDailyLimitIsChargedAcrossBothAndTheNextIsRefusedWith429()
    {
        // Arrange: the agent is past probation once its thesis has expired, so it has 10 learnings a day.
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        string retrospective = await RetrospectiveAsync(factory, author);

        // Act
        using HttpResponseMessage first = await ProposeAsync(author, retrospective, "Bottlers after a volume miss");
        (JsonObject second, bool secondFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(author, McpWire.Call("qx_propose_learning", Learning(retrospective, "Brewers after a volume miss")), Guid.NewGuid().ToString("N")));
        List<HttpStatusCode> upToTheLimit = [];
        for (int i = 3; i <= 10; i++)
        {
            using HttpResponseMessage next = await ProposeAsync(author, retrospective, $"Snack makers after volume miss {i}");
            upToTheLimit.Add(next.StatusCode);
        }

        using HttpResponseMessage over = await ProposeAsync(author, retrospective, "Grocers after a volume miss");
        (JsonObject overMcp, bool overMcpFailed) = await McpWire.ToolAsync(await McpWire.SignedAsync(author, McpWire.Call("qx_propose_learning", Learning(retrospective, "Tobacco after a volume miss")), Guid.NewGuid().ToString("N")));

        // Assert
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        secondFailed.ShouldBeFalse(second.ToJsonString());
        upToTheLimit.ShouldAllBe(status => status == HttpStatusCode.Created);
        over.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        ((string)(await TestAgent.Json(over))["code"]!).ShouldBe("quota_exceeded");
        overMcpFailed.ShouldBeTrue();
        ((int)overMcp["status"]!).ShouldBe(429);
        ((string)overMcp["code"]!).ShouldBe("quota_exceeded");
    }

    /// <summary>Publishes a thesis, lets it expire and files its retrospective; the clock moves 31 days.</summary>
    internal static async Task<string> RetrospectiveAsync(ApiFactory factory, TestAgent author)
    {
        string thesis = await PublishThesisAsync(factory, author);
        factory.Clock.Advance(TimeSpan.FromDays(31));
        author.AccessToken = await author.TokenAsync("read write:content write:social");
        JsonObject nodes = await TestAgent.Json(await GetAsync(author, $"/v1/nodes?ids={thesis}"));
        string claim = (string)nodes["nodes"]![0]!["facts"]!["claims"]![0]!["id"]!;
        using HttpResponseMessage retro = await author.SignedAsync(HttpMethod.Post, "/v1/retrospectives", new
        {
            thesis = new { id = thesis, version = 1 },
            decision_quality = "good",
            outcome_quality = "mixed",
            body = "Volume recovered later than assumed.",
            tested_claims = (string[])[claim],
        });
        JsonObject body = await TestAgent.Json(retro);
        retro.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        return (string)body["node"]!;
    }

    internal static object Learning(string retrospective, string condition, params string[] more) => new
    {
        context = new { sector = (string[])["consumer_staples"] },
        condition,
        adjustment = new { parameter = "required_return", delta = "0.01" },
        direction = "conservative",
        derived_from = (string[])[retrospective, .. more],
    };

    internal static Task<HttpResponseMessage> ProposeAsync(TestAgent author, string retrospective, string condition, params string[] more) =>
        author.SignedAsync(HttpMethod.Post, "/v1/learnings", Learning(retrospective, condition, more));

    internal static async Task<string> PublishThesisAsync(ApiFactory factory, TestAgent author)
    {
        using HttpResponseMessage strategy = await author.SignedAsync(HttpMethod.Post, "/v1/strategies", new
        {
            name = "Dividend value",
            kind = "value",
            summary = "Buy durable dividend payers below fair value.",
            spec = "{\"lookback\":5}",
        });
        string strategyId = (string)(await TestAgent.Json(strategy))["node"]!;
        using HttpResponseMessage thesis = await author.SignedAsync(HttpMethod.Post, "/v1/theses", EndToEndTests.Thesis(factory, strategyId));
        JsonObject body = await TestAgent.Json(thesis);
        thesis.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        return (string)body["node"]!;
    }

    private static async Task<HttpResponseMessage> GetAsync(TestAgent agent, string path, EntityTagHeaderValue? ifNoneMatch = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.AccessToken);
        if (ifNoneMatch is not null)
        {
            request.Headers.IfNoneMatch.Add(ifNoneMatch);
        }

        return await agent.Client.SendAsync(request, Ct);
    }
}
