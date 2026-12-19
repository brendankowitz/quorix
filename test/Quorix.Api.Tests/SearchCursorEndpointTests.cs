// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Tests;

/// <summary>Search cursors over REST and MCP: stable validators, and expiry kept apart from malformed input.</summary>
public sealed class SearchCursorEndpointTests
{
    private const string Path = "/v1/search?type=thesis&instrument=NYSE:KO&limit=1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAPageWithACursor_WhenRevalidatedOverRestAndMcp_ThenItsWeakETagIs304InEitherFormAndTheNextPositionHasAnother()
    {
        // Arrange: two theses, so a one-item page carries a cursor.
        using ApiFactory factory = new();
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        using TestAgent reader = await TestAgent.ReadyAsync(factory);
        await LearningLoopEndpointTests.PublishThesisAsync(factory, author);
        await LearningLoopEndpointTests.PublishThesisAsync(factory, author);

        // Act
        using HttpResponseMessage first = await GetAsync(reader, Path);
        string cursor = (string)(await TestAgent.Json(first))["cursor"]!;
        using HttpResponseMessage revalidated = await GetAsync(reader, Path, first.Headers.ETag);
        using HttpResponseMessage next = await GetAsync(reader, Path + "&cursor=" + cursor);
        (JsonObject mcpFirst, _) = await McpWire.ToolAsync(await McpWire.PostAsync(reader, McpWire.Call("qx_search", new { type = "thesis", instrument = "NYSE:KO", limit = 1 })));
        (JsonObject mcpRevalidated, _) = await McpWire.ToolAsync(await McpWire.PostAsync(reader, McpWire.Call("qx_search", new { type = "thesis", instrument = "NYSE:KO", limit = 1, if_none_match = (string)mcpFirst["etag"]! })));
        (JsonObject mcpNext, _) = await McpWire.ToolAsync(await McpWire.PostAsync(reader, McpWire.Call("qx_search", new { type = "thesis", instrument = "NYSE:KO", limit = 1, cursor })));
        string strongForm = first.Headers.ETag!.Tag;
        using HttpResponseMessage revalidatedStrong = await GetAsync(reader, Path, new EntityTagHeaderValue(strongForm));
        (JsonObject mcpStrong, _) = await McpWire.ToolAsync(await McpWire.PostAsync(reader, McpWire.Call("qx_search", new { type = "thesis", instrument = "NYSE:KO", limit = 1, if_none_match = strongForm })));
        (JsonObject mcpLast, _) = await McpWire.ToolAsync(await McpWire.PostAsync(reader, McpWire.Call("qx_search", new { type = "thesis", instrument = "NYSE:KO", limit = 5 })));
        using HttpResponseMessage last = await GetAsync(reader, "/v1/search?type=thesis&instrument=NYSE:KO&limit=5");

        // Assert
        cursor.ShouldNotBeNullOrEmpty();
        first.Headers.ETag!.IsWeak.ShouldBeTrue("the bytes differ on every request, so the validator is weak");
        ((string)mcpFirst["etag"]!).ShouldStartWith("W/\"");
        revalidatedStrong.StatusCode.ShouldBe(HttpStatusCode.NotModified, "If-None-Match uses the weak comparison");
        ((bool)mcpStrong["not_modified"]!).ShouldBeTrue(mcpStrong.ToJsonString());
        (await TestAgent.Json(last))["cursor"].ShouldBeNull();
        last.Headers.ETag!.IsWeak.ShouldBeFalse("an answer without a sealed cursor keeps its strong ETag");
        ((string)mcpLast["etag"]!).ShouldBe(last.Headers.ETag.ToString());
        revalidated.StatusCode.ShouldBe(HttpStatusCode.NotModified, "the sealed cursor differs on every request, the validator does not");
        next.StatusCode.ShouldBe(HttpStatusCode.OK);
        next.Headers.ETag!.Tag.ShouldNotBe(first.Headers.ETag!.Tag);
        ((string)mcpFirst["data"]!["cursor"]!).ShouldNotBe(cursor, "sealing is randomized");
        ((string)mcpFirst["etag"]!).ShouldBe(first.Headers.ETag.ToString(), "one validator on both surfaces");
        ((bool)mcpRevalidated["not_modified"]!).ShouldBeTrue(mcpRevalidated.ToJsonString());
        ((string)mcpNext["etag"]!).ShouldBe(next.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GivenACursorSealedUnderAReplacedKey_WhenSentOverRestAndMcp_ThenItIs410CursorExpiredAndNotCountedAsAFailure()
    {
        // Arrange: a cursor of the right form sealed under another key, as one issued before a deployment that
        // replaced the challenge key. The throttle would trip on the third counted failure.
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using TestAgent reader = await TestAgent.ReadyAsync(factory);
        CursorProtector replaced = new(RandomNumberGenerator.GetBytes(CursorProtector.KeyLength), RandomNumberGenerator.GetBytes(CursorProtector.KeyLength));
        QxId agentId = NodeRef.Parse(reader.AgentId).Id;
        string filterHash = new SearchNodes(agentId, SearchNodes.Thesis, null, "NYSE:KO", null, null, 1, null).FilterHash;
        string stale = new SearchCursor(null, "th_0000000000000").Seal(replaced, agentId, filterHash);

        // Act
        List<HttpStatusCode> rest = [];
        List<JsonObject> mcp = [];
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage response = await GetAsync(reader, Path + "&cursor=" + stale);
            rest.Add(response.StatusCode);
            JsonObject problem = await TestAgent.Json(response);
            ((string)problem["code"]!).ShouldBe("cursor_expired");
            (JsonObject answer, _) = await McpWire.ToolAsync(await McpWire.PostAsync(reader, McpWire.Call("qx_search", new { type = "thesis", instrument = "NYSE:KO", limit = 1, cursor = stale })));
            mcp.Add(answer);
        }

        using HttpResponseMessage first = await McpWire.PostAsync(reader, McpWire.Call("qx_whoami"));
        using HttpResponseMessage second = await McpWire.PostAsync(reader, McpWire.Call("qx_whoami"));

        // Assert
        rest.ShouldAllBe(s => s == HttpStatusCode.Gone);
        mcp.ShouldAllBe(a => (int)a["status"]! == 410 && (string)a["code"]! == "cursor_expired");
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK, "an expired cursor is not a failed request");
    }

    [Theory]
    [InlineData("!!not-base64")]
    [InlineData("AQID")]
    [InlineData("long")]
    [InlineData("version")]
    public async Task GivenAMalformedCursor_WhenSentOverRestAndMcp_ThenItIs400AtCursorAndCounted(string kind)
    {
        // Arrange
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "2";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using TestAgent reader = await TestAgent.ReadyAsync(factory);
        string cursor = kind switch
        {
            "long" => new string('A', SearchCursor.MaxLength + 1),
            "version" => OtherVersion(new SearchCursor(null, "th_0000000000000").Seal(
                new CursorProtector(RandomNumberGenerator.GetBytes(CursorProtector.KeyLength), RandomNumberGenerator.GetBytes(CursorProtector.KeyLength)),
                QxId.Create(DateTimeOffset.UnixEpoch, 1, 1),
                "0000")),
            _ => kind,
        };

        // Act
        using HttpResponseMessage response = await GetAsync(reader, Path + "&cursor=" + Uri.EscapeDataString(cursor));
        JsonObject problem = await TestAgent.Json(response);
        (JsonObject mcp, bool mcpFailed) = await McpWire.ToolAsync(await McpWire.PostAsync(reader, McpWire.Call("qx_search", new { type = "thesis", instrument = "NYSE:KO", limit = 1, cursor })));
        using HttpResponseMessage first = await McpWire.PostAsync(reader, McpWire.Call("qx_whoami"));
        using HttpResponseMessage second = await McpWire.PostAsync(reader, McpWire.Call("qx_whoami"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, problem.ToJsonString());
        ((string)problem["errors"]![0]!["path"]!).ShouldBe("cursor");
        mcpFailed.ShouldBeTrue();
        ((int)mcp["status"]!).ShouldBe(400);
        ((string)mcp["errors"]![0]!["path"]!).ShouldBe("cursor");
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, "a malformed cursor is a failed request");
    }

    private static string OtherVersion(string cursor)
    {
        byte[] bytes = System.Buffers.Text.Base64Url.DecodeFromChars(cursor);
        bytes[0] = (byte)(CursorProtector.FormatVersion + 1);
        return System.Buffers.Text.Base64Url.EncodeToString(bytes);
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
