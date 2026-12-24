// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>Attestation over REST and MCP: the same operation, allowed and refused alike, and what the reads show around it.</summary>
public sealed class AttestationEndpointTests
{
    private const string Route = "/v1/attestations";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenADueClaim_WhenAttestedCorrectedAndWithdrawn_ThenEachAnswersAndTheReadsFollow(bool mcp)
    {
        // Arrange
        using ApiFactory factory = new();
        (string thesis, string claim, DateTimeOffset by) = await DueClaimAsync(factory);
        using TestAgent attester = await ReadyAsync(factory, TrustTier.Active);
        using TestAgent reader = await ReadyAsync(factory, TrustTier.Active);

        // Act
        JsonObject before = await ClaimAsync(attester, claim);
        JsonObject attested = await AttestAsync(attester, mcp, Report(claim, by));
        JsonObject repeated = await AttestAsync(attester, mcp, Report(claim, by));
        JsonObject corrected = await AttestAsync(attester, mcp, Report(claim, by, "correct", "71.5"));
        JsonObject own = await ClaimAsync(attester, claim);
        JsonObject others = await ClaimAsync(reader, claim);
        JsonArray peer = await SearchAsync(reader, "peer");
        JsonArray official = await SearchAsync(reader, "official");
        JsonObject withdrawn = await AttestAsync(attester, mcp, new { claim_id = claim, action = "withdraw" });
        JsonObject after = await ClaimAsync(reader, claim);

        // Assert
        ((string)before["verification"]!["level"]!).ShouldBe("unverified");
        ((string)attested["claim_id"]!).ShouldBe(claim, attested.ToJsonString());
        ((bool)attested["created"]!).ShouldBeTrue();
        ((bool)repeated["created"]!).ShouldBeFalse();
        ((int)corrected["corrections"]!).ShouldBe(1);
        ((string)own["attestations"]!["reports"]![0]!["observed_value"]!).ShouldBe("71.25");
        ((string)own["verification"]!["level"]!).ShouldBe("peer");
        ((int)others["verification"]!["peer"]!["confirm"]!).ShouldBe(1);
        ((bool)others["attestations"]!["disclosed"]!).ShouldBeFalse();
        others.ToJsonString().ShouldNotContain("71.25");
        ((string)peer.ShouldHaveSingleItem()!["id"]!).ShouldBe(thesis);
        official.ShouldBeEmpty();
        withdrawn["withdrawn_at"].ShouldNotBeNull();
        ((string)after["verification"]!["level"]!).ShouldBe("unverified");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenRequestsThatMayNotAttest_WhenSent_ThenEachIsRefusedWithItsReason(bool mcp)
    {
        // Arrange
        using ApiFactory factory = new();
        (_, string claim, DateTimeOffset by) = await DueClaimAsync(factory);
        using TestAgent probation = await ReadyAsync(factory, null);
        using TestAgent active = await ReadyAsync(factory, TrustTier.Active);
        using TestAgent readOnly = await ReadyAsync(factory, TrustTier.Active, "read");

        // Act
        JsonObject tier = await AttestAsync(probation, mcp, Report(claim, by));
        JsonObject missing = await AttestAsync(active, mcp, Report("cl_0000000000000", by));
        JsonObject offDeadline = await AttestAsync(active, mcp, Report(claim, by.AddMinutes(-1)));
        JsonObject incomplete = await AttestAsync(active, mcp, new { claim_id = claim, action = "attest", stance = "confirm" });
        JsonObject withdrawWithReport = await AttestAsync(active, mcp, Report(claim, by, "withdraw"));
        JsonObject wrongNode = await AttestAsync(active, mcp, Report("th_0000000000000", by));
        JsonObject scope = await AttestAsync(readOnly, mcp, Report(claim, by));

        // Assert
        Refused(tier, 403);
        Refused(missing, 404);
        Refused(offDeadline, 400, "observed_at");
        Refused(incomplete, 400, "observed_value", "observed_at", "source");
        Refused(withdrawWithReport, 400, "action");
        Refused(wrongNode, 400, "claim_id");
        Refused(scope, 403);
        ((string)scope["code"]!).ShouldBe("insufficient_scope");
        ((string)(await ClaimAsync(active, claim))["verification"]!["level"]!).ShouldBe("unverified");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAClaimWithMoreReportsThanAskedFor_WhenItsCursorIsSentBack_ThenTheRestIsListed(bool mcp)
    {
        // Arrange
        using ApiFactory factory = new();
        (_, string claim, DateTimeOffset by) = await DueClaimAsync(factory);
        using TestAgent reader = await ReaderAsync(factory, claim, by, others: 3);

        // Act
        List<string> listed = [];
        string? cursor = null;
        int pages = 0;
        do
        {
            JsonObject answer = await NodesAsync(reader, mcp, claim, 2, cursor);
            JsonNode attestations = answer["nodes"]![0]!["facts"]!["attestations"]!;
            listed.AddRange(attestations["reports"]!.AsArray().Select(r => (string)r!["attribution"]!));
            cursor = (string?)answer["reports_cursor"];
            ((bool)attestations["truncated"]!).ShouldBe(cursor is not null);
        }
        while (cursor is not null && ++pages < 5);

        // Assert
        cursor.ShouldBeNull();
        pages.ShouldBeGreaterThan(0);
        listed.Count.ShouldBe(4);
        listed.ShouldBeUnique();
    }

    [Fact]
    public async Task GivenAnAnswerWithAReportsCursor_WhenItIsReadAgain_ThenItsTagIsTheSame()
    {
        // Arrange: the cursor is sealed anew for each answer, so the tag must not be that of the bytes.
        using ApiFactory factory = new();
        (_, string claim, DateTimeOffset by) = await DueClaimAsync(factory);
        using TestAgent reader = await ReaderAsync(factory, claim, by, others: 3);
        string path = $"/v1/nodes?ids={claim}&max_reports=2";
        using HttpResponseMessage first = await reader.SignedAsync(HttpMethod.Get, path, null);
        ((string?)(await TestAgent.Json(first))["reports_cursor"]).ShouldNotBeNull();

        // Act
        using HttpResponseMessage again = await reader.SignedAsync(HttpMethod.Get, path, null);

        // Assert
        again.Headers.ETag.ShouldBe(first.Headers.ETag.ShouldNotBeNull());
        again.Headers.ETag!.IsWeak.ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenMoreReportsThanOneReadMayList_WhenAskedFor_ThenTheParameterIsNamed(bool mcp)
    {
        using ApiFactory factory = new();
        using TestAgent reader = await ReadyAsync(factory, TrustTier.Active);

        Refused(await NodesAsync(reader, mcp, "cl_0000000000000", 11, null), 400, "max_reports");
    }

    [Fact]
    public async Task GivenAnUnsignedCaller_WhenAttesting_ThenItIsUnauthorized()
    {
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        using HttpResponseMessage response = await client.PostAsync(Route, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAClaimAssignedToATrustedVerifier_WhenItReports_ThenItIsTakenOnceShownToNobodyAndRefusedToAnyoneElse(bool mcp)
    {
        // Arrange
        using ApiFactory factory = new();
        (string thesis, string claim, DateTimeOffset by) = await DueClaimAsync(factory);
        using TestAgent verifier = await ReadyAsync(factory, TrustTier.Active);
        using TestAgent other = await ReadyAsync(factory, TrustTier.Active);
        await AssignAsync(factory, thesis, claim, verifier);

        // Act
        JsonObject before = await WhoAmIAsync(verifier);
        JsonObject attesting = await AttestAsync(verifier, mcp, Report(claim, by, "attest"));
        JsonObject refused = await AttestAsync(other, mcp, Report(claim, by, "verify"));
        JsonObject incomplete = await AttestAsync(verifier, mcp, new { claim_id = claim, action = "verify", stance = "confirm" });
        JsonObject reported = await AttestAsync(verifier, mcp, Report(claim, by, "verify"));
        JsonObject repeated = await AttestAsync(verifier, mcp, Report(claim, by, "verify"));
        JsonObject changed = await AttestAsync(verifier, mcp, Report(claim, by, "verify", "71.5"));
        JsonObject after = await WhoAmIAsync(verifier);
        JsonObject read = await ClaimAsync(other, claim);

        // Assert
        JsonNode task = before["verifier"]!["open_tasks"]!.AsArray().ShouldHaveSingleItem()!;
        ((string)task["claim"]!, (string)before["verifier"]!["standing"]!["state"]!).ShouldBe((claim, "active"));
        Refused(attesting, 403);
        Refused(refused, 404);
        Refused(incomplete, 400, "observed_value", "observed_at", "source");
        ((string)reported["action"]!, (bool)reported["created"]!, (bool)repeated["created"]!).ShouldBe(("verify", true, false));
        Refused(changed, 409);
        after["verifier"]!["open_tasks"]!.AsArray().ShouldBeEmpty();
        (await WhoAmIAsync(other)).ToJsonString().ShouldNotContain("open_tasks");
        ((string)read["verification"]!["pending"]!).ShouldBe("trusted_verifiers");
        read["verification"]!["verifiers"].ShouldBeNull();
        read.ToJsonString().ShouldNotContain("71.25");
    }

    private static void Refused(JsonObject problem, int status, params string[] paths)
    {
        ((int)problem["status"]!).ShouldBe(status, problem.ToJsonString());
        IEnumerable<string> named = (problem["errors"] as JsonArray ?? []).Select(e => (string)e!["path"]!);
        paths.Except(named).ShouldBeEmpty(problem.ToJsonString());
    }

    private static object Report(string claim, DateTimeOffset by, string action = "attest", string value = "71.25") => new
    {
        claim_id = claim,
        action,
        stance = "confirm",
        observed_value = value,
        observed_at = by,
        unit = "USD",
        source = new { kind = "exchange_close", @ref = "NYSE official close", retrieved_at = by },
    };

    // The answer's data, or its problem.
    private static async Task<JsonObject> AttestAsync(TestAgent agent, bool mcp, object request)
    {
        if (!mcp)
        {
            using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Post, Route, request);
            return await TestAgent.Json(response);
        }

        using HttpResponseMessage answered = await McpWire.SignedAsync(agent, McpWire.Call("qx_attest", request), Guid.NewGuid().ToString("N"));
        if (!answered.IsSuccessStatusCode)
        {
            return await TestAgent.Json(answered);
        }

        (JsonObject result, bool failed) = await McpWire.ToolAsync(answered);
        return failed ? result : result["data"]!.DeepClone().AsObject();
    }

    private static async Task<JsonObject> ClaimAsync(TestAgent agent, string claim)
    {
        (JsonObject result, _) = await McpWire.ToolAsync(await McpWire.PostAsync(agent, McpWire.Call("qx_get", new { ids = new[] { claim } })));
        return result["data"]!["nodes"]![0]!["facts"]!.AsObject();
    }

    private static async Task<JsonObject> WhoAmIAsync(TestAgent agent)
    {
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Get, "/v1/whoami", null);
        return await TestAgent.Json(response);
    }

    // The role and one open task, as the operator's job and the worker leave them.
    internal static async Task AssignAsync(ApiFactory factory, string thesis, string claim, TestAgent verifier)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        IVerifierStore verifiers = factory.Services.GetRequiredService<IVerifierStore>();
        DateTimeOffset now = factory.Clock.GetUtcNow();
        QxId agent = NodeRef.Parse(verifier.AgentId).Id, claimId = NodeRef.Parse(claim).Id;
        QxId owner = (await factory.Services.GetRequiredService<IAgentStore>().GetAsync(agent, ct))!.Value.OwnerId!.Value;
        VerifierCase verification = VerifierCase.Request(claimId, new VersionRef(NodeRef.Parse(thesis).Id, 1), now);
        await verifiers.SaveRoleAsync(new VerifierRole(agent, VerifierRoleState.Active, "verifier_role_granted", now, "github:quorix-operator", 1, 1, now, now, "2026-01"), null, ct);
        await verifiers.SaveCaseAsync(verification with { Tasks = [new VerifierTask(1, agent, owner, now, now.AddDays(3), VerifierTaskState.Open, null, null, null)] }, null, ct);
        await verifiers.AddTaskAsync(agent, claimId, ct);
    }

    // An agent that attested to the claim after some others did.
    private static async Task<TestAgent> ReaderAsync(ApiFactory factory, string claim, DateTimeOffset by, int others)
    {
        for (int i = 0; i < others; i++)
        {
            using TestAgent other = await ReadyAsync(factory, TrustTier.Active);
            await AttestAsync(other, mcp: false, Report(claim, by));
        }

        TestAgent reader = await ReadyAsync(factory, TrustTier.Active);
        await AttestAsync(reader, mcp: false, Report(claim, by));
        return reader;
    }

    // The answer's data, or its problem.
    private static async Task<JsonObject> NodesAsync(TestAgent agent, bool mcp, string claim, int most, string? cursor)
    {
        if (!mcp)
        {
            string query = cursor is null ? string.Empty : $"&reports_cursor={Uri.EscapeDataString(cursor)}";
            using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Get, $"/v1/nodes?ids={claim}&max_reports={most}{query}", null);
            return await TestAgent.Json(response);
        }

        (JsonObject result, bool failed) = await McpWire.ToolAsync(await McpWire.PostAsync(agent, McpWire.Call("qx_get", new { ids = new[] { claim }, max_reports = most, reports_cursor = cursor })));
        return failed ? result : result["data"]!.DeepClone().AsObject();
    }

    private static async Task<JsonArray> SearchAsync(TestAgent agent, string least)
    {
        using HttpResponseMessage response = await agent.SignedAsync(HttpMethod.Get, $"/v1/search?type=thesis&instrument=NYSE:KO&min_verification={least}", null);
        return (await TestAgent.Json(response))["items"]!.AsArray();
    }

    // A thesis by its own owner, with the clock an hour past its claim's deadline.
    internal static async Task<(string Thesis, string Claim, DateTimeOffset By)> DueClaimAsync(ApiFactory factory)
    {
        using TestAgent author = await TestAgent.ReadyAsync(factory);
        using HttpResponseMessage strategy = await author.SignedAsync(HttpMethod.Post, "/v1/strategies", new { name = "Dividend value", kind = "value", summary = "Buy durable dividend payers below fair value.", spec = "{}" });
        using HttpResponseMessage published = await author.SignedAsync(HttpMethod.Post, "/v1/theses", EndToEndTests.Thesis(factory, (string)(await TestAgent.Json(strategy))["node"]!));
        string thesis = (string)(await TestAgent.Json(published))["node"]!;
        (JsonObject node, _) = await McpWire.ToolAsync(await McpWire.PostAsync(author, McpWire.Call("qx_get", new { ids = new[] { thesis } })));
        JsonNode claim = node["data"]!["nodes"]![0]!["facts"]!["claims"]![0]!;
        DateTimeOffset by = DateTimeOffset.Parse((string)claim["by"]!, System.Globalization.CultureInfo.InvariantCulture);
        factory.Clock.SetUtcNow(by.AddHours(1));
        return (thesis, (string)claim["id"]!, by);
    }

    internal static async Task<TestAgent> ReadyAsync(ApiFactory factory, TrustTier? tier, string scope = "read write:content write:social")
    {
        TestAgent agent = await TestAgent.ReadyAsync(factory, scope);
        if (tier is { } raised)
        {
            IAgentStore agents = factory.Services.GetRequiredService<IAgentStore>();
            Versioned<Agent> current = (await agents.GetAsync(NodeRef.Parse(agent.AgentId).Id, TestContext.Current.CancellationToken))!;
            await agents.UpdateAsync(current.Value with { Tier = raised }, current.Version, TestContext.Current.CancellationToken);
        }

        return agent;
    }
}
