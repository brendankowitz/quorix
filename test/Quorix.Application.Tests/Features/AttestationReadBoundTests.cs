// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Application.Content;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>What one read of many attested claims may cost and answer with: the bounds hold for the whole request, not for each claim.</summary>
public sealed class AttestationReadBoundTests
{
    private const int Claims = GetNodes.MaxIds;

    // Each candidate costs the reads of its author's standing; the rest is what the ten claims cost without reports.
    private const int ReadsPerCandidate = 5;
    private const int ReadsPerClaim = 9;
    private const int MostCandidates = GetNodes.MaxMaxReports * Application.Reads.ReportBudget.CandidatesPerReport;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenTenPublicClaimsWithManyReports_WhenReadWithTheMostReports_ThenTheReadsAreBoundedForTheWholeRequest(bool hidden)
    {
        // Arrange: ten claims with fifteen attesters each, no two the same; hidden, every author is banned.
        CallCounter reads = new();
        using AttestationScenario s = await PublicAsync(reads, attesters: 15, corrections: 0, hidden);
        (QxId caller, _) = await s.Host.SeedAgentAsync();
        reads.Reset();

        // Act
        GetNodesResult result = (await s.Host.SendAsync(new GetNodes(caller, Ids(s), GetNodes.MaxMaxReports))).Value;

        // Assert
        JsonElement[] claims = Attestations(result);
        claims.Length.ShouldBe(Claims);
        claims.Sum(c => c.GetProperty("reports").GetArrayLength()).ShouldBe(hidden ? 0 : GetNodes.MaxMaxReports);
        claims.ShouldAllBe(c => c.GetProperty("truncated").GetBoolean());
        reads.Of("IAttestationStore.ListAsync").ShouldBeLessThanOrEqualTo(MostCandidates, reads.ToString());
        reads.Total.ShouldBeLessThanOrEqualTo((Claims * ReadsPerClaim) + ((hidden ? MostCandidates : GetNodes.MaxMaxReports) * ReadsPerCandidate), reads.ToString());
    }

    [Fact]
    public async Task GivenTenPublicClaimsWithTheLongestHistories_WhenReadWithTheMostReports_ThenTheAnswerIsWithinTheTokenMaximum()
    {
        // Arrange: three corrections each, and every source as long as it may be.
        using AttestationScenario s = await PublicAsync(new CallCounter(), attesters: 3, AttestationRecord.MaxCorrections, hidden: false);
        (QxId caller, _) = await s.Host.SeedAgentAsync();

        // Act
        GetNodesResult result = (await s.Host.SendAsync(new GetNodes(caller, Ids(s), GetNodes.MaxMaxReports))).Value;

        // Assert: the maximum is that of the platform spec's read tools; prose and JSON run at about four characters a token.
        const int MaxTokens = 12_000, CharactersPerToken = 4;
        Attestations(result).Sum(c => c.GetProperty("reports").GetArrayLength()).ShouldBe(GetNodes.MaxMaxReports);
        JsonSerializer.Serialize(result, JsonSerializerOptions.Web).Length.ShouldBeLessThanOrEqualTo(MaxTokens * CharactersPerToken);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(1_000, false)]
    public async Task GivenEmptyPagesBeforeAClaimsThesis_WhenItIsRead_ThenItIsShownOrTheAnswerIsToTryAgainAndNeverMissing(int emptyPages, bool found)
    {
        // Arrange
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        (QxId caller, _) = await s.Host.SeedAgentAsync();
        s.Host.Edges.EmptyIncomingPages = emptyPages;

        // Act
        QxResult<GetNodesResult> read = await s.Host.SendAsync(new GetNodes(caller, [new NodeRef(NodeType.Claim, s.Claim.Id).ToString()]));

        // Assert
        (read.IsSuccess, read.Error?.Code).ShouldBe((found, found ? null : QxErrorCodes.Conflict));
        if (found)
        {
            (read.Value.Nodes.Count, read.Value.NotFound.Count).ShouldBe((1, 0));
        }
    }

    [Fact]
    public async Task GivenMoreClaimsThanReportsAskedFor_WhenRead_ThenTheFirstClaimsListOneAndEveryClaimHasItsCounts()
    {
        using AttestationScenario s = await PublicAsync(new CallCounter(), attesters: 2, corrections: 0, hidden: false);
        (QxId caller, _) = await s.Host.SeedAgentAsync();

        GetNodesResult few = (await s.Host.SendAsync(new GetNodes(caller, Ids(s)))).Value;
        GetNodesResult none = (await s.Host.SendAsync(new GetNodes(caller, Ids(s), 0))).Value;

        few.ReportsCursor.ShouldBeNull();
        Attestations(few).Select(c => c.GetProperty("reports").GetArrayLength()).ShouldBe([1, 1, 1, 1, 1, 0, 0, 0, 0, 0]);
        Attestations(none).ShouldAllBe(c => c.GetProperty("disclosed").GetBoolean() && c.GetProperty("reports").GetArrayLength() == 0 && c.GetProperty("truncated").GetBoolean());
        foreach (AgentNode node in few.Nodes.Concat(none.Nodes))
        {
            JsonSerializer.SerializeToElement(node.Facts["verification"]).GetProperty("peer").GetProperty("confirm").GetInt32().ShouldBe(2);
        }
    }

    [Fact]
    public async Task GivenATruncatedClaim_WhenItsCursorIsFollowed_ThenEveryVisibleReportIsListedOnce()
    {
        // Arrange: 23 reports, the reader's own and two of banned agents among them.
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        for (int i = 0; i < 20; i++)
        {
            await s.AttesterAsync();
        }

        (QxId caller, _) = await s.AttesterAsync();
        for (int i = 0; i < 2; i++)
        {
            await BanAsync(s, (await s.AttesterAsync()).Agent);
        }

        // Act
        List<string> listed = [];
        string? cursor = null;
        for (int page = 0; page < 10; page++)
        {
            GetNodesResult result = (await s.Host.SendAsync(new GetNodes(caller, [s.ClaimNode.ToString()], 4, cursor))).Value;
            JsonElement answer = Attestations(result).ShouldHaveSingleItem();
            listed.AddRange(answer.GetProperty("reports").EnumerateArray().Select(r => r.GetProperty("attribution").GetString()!));
            cursor = result.ReportsCursor;
            answer.GetProperty("truncated").GetBoolean().ShouldBe(cursor is not null);
            if (cursor is null)
            {
                break;
            }
        }

        // Assert
        cursor.ShouldBeNull();
        listed.Count.ShouldBe(21);
        listed.ShouldBeUnique();
        listed[0].ShouldBe($"agent:{(await s.Host.Agents.GetAsync(caller, Ct))!.Value.Handle}");
    }

    [Fact]
    public async Task GivenACursorBehindAHiddenReport_WhenItIsRead_ThenItDoesNotNameTheReport()
    {
        // Arrange: only banned attesters, so the position is right after one of them.
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        List<QxId> hidden = [];
        for (int i = 0; i < 6; i++)
        {
            hidden.Add((await s.AttesterAsync()).Agent);
            await BanAsync(s, hidden[^1]);
        }

        (QxId caller, _) = await s.AttesterAsync();

        // Act
        GetNodesResult result = (await s.Host.SendAsync(new GetNodes(caller, [s.ClaimNode.ToString()], 1))).Value;
        GetNodesResult first = (await s.Host.SendAsync(new GetNodes(caller, [s.ClaimNode.ToString()], 2))).Value;

        // Assert: with no place besides the caller's own report there is no position yet; otherwise it is sealed.
        result.ReportsCursor.ShouldBeNull();
        string decoded = System.Text.Encoding.Latin1.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(first.ReportsCursor.ShouldNotBeNull()));
        hidden.ShouldAllBe(a => !decoded.Contains(a.ToString(), StringComparison.Ordinal) && !first.ReportsCursor.Contains(a.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAnotherReadersCursor_WhenACallerThatHasNotAttestedSendsIt_ThenItIsRefusedAndNoReportIsShown()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        await s.AttesterAsync();
        await s.AttesterAsync();
        (QxId attester, _) = await s.AttesterAsync();
        (QxId caller, _) = await s.Host.SeedAgentAsync();
        string claim = s.ClaimNode.ToString();
        string cursor = (await s.Host.SendAsync(new GetNodes(attester, [claim], 2))).Value.ReportsCursor.ShouldNotBeNull();

        QxResult<GetNodesResult> refused = await s.Host.SendAsync(new GetNodes(caller, [claim], 2, cursor));
        GetNodesResult read = (await s.Host.SendAsync(new GetNodes(caller, [claim], 2))).Value;

        refused.Error!.Code.ShouldBe(QxError.CursorExpired("").Code);
        read.ReportsCursor.ShouldBeNull();
        JsonElement answer = Attestations(read).ShouldHaveSingleItem();
        answer.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null).Select(p => p.Name).ShouldBe(["opens_at", "closes_at", "disclosed"]);
    }

    [Fact]
    public async Task GivenABadReportCountOrCursor_WhenRead_ThenTheParameterIsNamed()
    {
        using AttestationScenario s = await PublicAsync(new CallCounter(), attesters: 2, corrections: 0, hidden: false);
        (QxId caller, _) = await s.Host.SeedAgentAsync();
        string[] ids = Ids(s);
        string cursor = (await s.Host.SendAsync(new GetNodes(caller, ids[..1], 1))).Value.ReportsCursor.ShouldNotBeNull();

        (GetNodes Query, string Path)[] refused =
        [
            (new GetNodes(caller, ids, -1), "max_reports"),
            (new GetNodes(caller, ids, GetNodes.MaxMaxReports + 1), "max_reports"),
            (new GetNodes(caller, ids, 1, cursor), "reports_cursor"),
            (new GetNodes(caller, [new NodeRef(NodeType.Thesis, s.Thesis.Id).ToString()], 1, cursor), "reports_cursor"),
            (new GetNodes(caller, ids[..1], 1, "not-a-cursor"), "reports_cursor"),
        ];
        foreach ((GetNodes query, string path) in refused)
        {
            (await s.Host.SendAsync(query)).Error!.Details.ShouldHaveSingleItem().Path.ShouldBe(path);
        }

        // Another claim's cursor is of the right form, and does not open.
        (await s.Host.SendAsync(new GetNodes(caller, ids[1..2], 1, cursor))).Error!.Code.ShouldBe(QxError.CursorExpired("").Code);
    }

    [Fact]
    public async Task GivenAThesisWhoseClaimsAllHaveManyReports_WhenItsPageIsRead_ThenItsListsShareOneBoundAndNoHistoryIsReadInVain()
    {
        // Arrange
        CallCounter reads = new();
        using AttestationScenario s = await PublicAsync(reads, attesters: 12, corrections: 0, hidden: false);
        reads.Reset();

        // Act
        ThesisView page = (await s.Host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, s.Thesis.Id).ToString()))).Value;

        // Assert: 10 over five claims, each author looked at once and one page of histories a claim.
        page.Claims.Select(c => c.Verification.Reports.ShouldNotBeNull()).ShouldAllBe(r => r.Items.Count == 2 && r.Truncated);
        reads.Of("IAttestationStore.ListAsync").ShouldBe(5);
        reads.Of("IAgentStore.GetAsync").ShouldBeLessThanOrEqualTo(GetThesisViewHandler.MaxReports + 1, reads.ToString());
    }

    // Two theses of five claims each, every claim official with its own attesters.
    private static async Task<AttestationScenario> PublicAsync(CallCounter reads, int attesters, int corrections, bool hidden)
    {
        TestHost host = new(b => reads
            .Around<IAgentStore>(b).Around<IOwnerStore>(b).Around<IEnforcementStore>(b).Around<IThesisStore>(b).Around<IEdgeStore>(b).Around<IAttestationStore>(b));
        ClaimInput[] claims = [.. Enumerable.Range(0, Claims / 2).Select(_ => TestHost.MetricClaim(host.Today.AddDays(10)))];
        AttestationScenario first = await AttestationScenario.CreateAsync(due: false, host, claims: claims);
        first.Second = (await AttestationScenario.CreateAsync(host: host, claims: claims)).Thesis;
        string source = string.Concat(Enumerable.Repeat("official close ", 14))[..AttestedReport.SourceRefMaxLength];
        foreach ((Thesis thesis, Claim claim) in AllClaims(first))
        {
            for (int i = 0; i < attesters; i++)
            {
                (QxId agent, _) = await host.SeedAgentAsync();
                await SendAsync(AttestAction.Attest, "71.25");
                for (int c = 1; c <= corrections; c++)
                {
                    await SendAsync(AttestAction.Correct, $"72.{c}");
                }

                if (hidden)
                {
                    await BanAsync(first, agent);
                }

                async Task SendAsync(AttestAction action, string value)
                {
                    QxResult<AttestationRecorded> sent = await host.SendAsync(new Attest(agent, claim.Id, action, first.Confirming(value, source) with { ObservedAt = claim.By, RetrievedAt = claim.By.AddTicks(1_234_567) }));
                    sent.IsSuccess.ShouldBeTrue(sent.Error?.ToString());
                }
            }

            await host.RecordResolutionAsync(first.Resolution(Verdict.Supported, 71.25m) with { ClaimId = claim.Id, Thesis = thesis.Ref }, Ct);
        }

        return first;
    }

    private static IEnumerable<(Thesis Thesis, Claim Claim)> AllClaims(AttestationScenario s) =>
        new[] { s.Thesis, s.Second! }.SelectMany(t => t.Claims.Select(c => (t, c)));

    private static string[] Ids(AttestationScenario s) => [.. AllClaims(s).Select(c => new NodeRef(NodeType.Claim, c.Claim.Id).ToString())];

    private static JsonElement[] Attestations(GetNodesResult result) =>
        [.. result.Nodes.Select(n => JsonSerializer.SerializeToElement(n.Facts["attestations"]))];

    private static Task<EnforcementAction> BanAsync(AttestationScenario s, QxId agent)
    {
        NodeRef subject = new(NodeType.Agent, agent);
        return s.Host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.AgentBan, "false_attestation", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
    }
}
