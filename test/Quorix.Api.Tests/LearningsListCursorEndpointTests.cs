// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

/// <summary>A learnings-list cursor that cannot be used is 410 and is not a failed request.</summary>
public sealed class LearningsListCursorEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenABadLearningsCursor_WhenTheListIsRead_ThenItIs410AndDoesNotCountTowardTheThrottle()
    {
        using ApiFactory factory = new();
        factory.Settings["Abuse:AutoThrottle:Threshold"] = "3";
        factory.Settings["Abuse:RateLimits:ThrottledPerMinute"] = "1";
        using HttpClient client = factory.Client("203.0.113.91");

        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage refused = await client.GetAsync(new Uri("/v1/views/learnings?cursor=nope", UriKind.Relative), Ct);
            JsonObject problem = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!.AsObject();
            refused.StatusCode.ShouldBe(HttpStatusCode.Gone, problem.ToJsonString());
            ((string)problem["code"]!).ShouldBe("cursor_expired");
        }

        using HttpResponseMessage first = await client.GetAsync(new Uri("/v1/views/learnings", UriKind.Relative), Ct);
        using HttpResponseMessage second = await client.GetAsync(new Uri("/v1/views/learnings", UriKind.Relative), Ct);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK, "an expired learnings cursor is not a failed request");
    }
}
