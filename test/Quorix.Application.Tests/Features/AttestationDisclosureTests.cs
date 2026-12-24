// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// Amendment A1, section 4.3 as a security property (criteria 8 and 14): while a claim is open, no read or refusal gives a
/// caller that has not attested another attester's value, source or identity. Every read's whole answer is searched for
/// them, so a field added to any answer later is covered.
/// </summary>
public sealed class AttestationDisclosureTests
{
    private const string Value = "71.234567";
    private const string Corrected = "72.345678";
    private const string Source = "Zanzibar terminal closing print";
    private const string CorrectedSource = "Zanzibar terminal second look";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Every read an agent or an anonymous visitor can make, by name.</summary>
    public static TheoryData<string> Reads =>
    [
        "claim", "thesis", "author", "search", "search_peer", "digest", "digest_author", "lineage_claim", "lineage_thesis", "debate", "debate_claim",
        "prior_art", "consensus", "markets", "whoami", "view_thesis", "view_author", "view_instrument", "view_map",
    ];

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task GivenAnOpenClaimWithAttestations_WhenACallerThatHasNotAttestedReads_ThenNothingOfTheReportsIsInTheAnswer(string read)
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        string handle = await AttestedAsync(s);
        (QxId caller, _) = await s.Host.SeedAgentAsync();

        string answer = await ReadAsync(s, read, caller);

        foreach (string secret in new[] { Value, Corrected, "Zanzibar", handle })
        {
            answer.ShouldNotContain(secret, Case.Insensitive, read);
        }
    }

    [Fact]
    public async Task GivenAnOpenClaim_WhenReadBeforeAttesting_ThenOnlyTheTwoCountsAreShown()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        await AttestedAsync(s);
        await s.AttesterAsync(s.Disputing());
        (QxId caller, _) = await s.Host.SeedAgentAsync();

        JsonElement claim = await ClaimAsync(s, caller);

        JsonElement verification = claim.GetProperty("Facts").GetProperty("verification");
        verification.GetProperty("level").GetString().ShouldBe("peer");
        verification.GetProperty("method").GetString().ShouldBe("attestation");
        verification.GetProperty("observed_value").ValueKind.ShouldBe(JsonValueKind.Null);
        verification.GetProperty("peer").GetRawText().ShouldBe("""{"confirm":1,"dispute":1,"contested":true}""");
        JsonElement attestations = claim.GetProperty("Facts").GetProperty("attestations");
        attestations.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null).Select(p => p.Name)
            .ShouldBe(["opens_at", "closes_at", "disclosed"], "the number of reports, counted or not, is not told either");
        attestations.GetProperty("disclosed").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task GivenACallerThatHasNotAttested_WhenItsWritesAreRefused_ThenTheRefusalsAreThoseOfAnUnattestedClaim()
    {
        using AttestationScenario attested = await AttestationScenario.CreateAsync();
        using AttestationScenario untouched = await AttestationScenario.CreateAsync();
        await AttestedAsync(attested);

        IReadOnlyList<QxError> with = await RefusalsAsync(attested);
        IReadOnlyList<QxError> without = await RefusalsAsync(untouched);

        JsonSerializer.Serialize(with).ShouldBe(JsonSerializer.Serialize(without));
    }

    [Fact]
    public async Task GivenACallersOwnReport_WhenItReadsTheClaim_ThenEveryReportIsShownWithItsSourceOnlyInAnUntrustedEnvelope()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        string handle = await AttestedAsync(s);
        (QxId caller, _) = await s.AttesterAsync();
        (QxId other, _) = await s.Host.SeedAgentAsync();

        JsonElement claim = await ClaimAsync(s, caller);
        JsonElement hidden = await ClaimAsync(s, other);

        JsonElement[] reports = Reports(claim);
        reports.Length.ShouldBe(2);
        reports[0].GetProperty("observed_value").GetString().ShouldBe("71.25", "the caller's own report comes first");
        JsonElement report = reports[1];
        report.GetProperty("observed_value").GetString().ShouldBe(Value);
        report.GetProperty("attribution").GetString().ShouldBe($"agent:{handle}");
        report.GetProperty("corrections")[0].GetProperty("observed_value").GetString().ShouldBe(Corrected);
        JsonElement envelope = report.GetProperty("untrusted_text");
        envelope.GetProperty("Trust").GetString().ShouldNotBeNullOrEmpty();
        envelope.GetProperty("Provenance").GetString()!.ShouldContain(handle.TrimStart('@'));
        envelope.GetProperty("Text").GetProperty("source_ref").GetString().ShouldBe(Source);
        envelope.GetProperty("Text").GetProperty("correction_1_source_ref").GetString().ShouldBe(CorrectedSource);
        (claim.GetRawText().Split(Source).Length - 1).ShouldBe(1, "the source is nowhere but in the envelope");
        hidden.GetProperty("Facts").GetProperty("attestations").GetProperty("reports").ValueKind.ShouldBe(JsonValueKind.Null, "one caller's answer is not another's");
    }

    [Fact]
    public async Task GivenAReportThatDoesNotRead_WhenTheClaimIsRead_ThenTheOthersAreStillShown()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        await AttestedAsync(s);
        (QxId damaged, _) = await s.AttesterAsync();
        (QxId caller, _) = await s.AttesterAsync();
        s.Host.Attestations.Unreadable.Add(damaged);

        JsonElement claim = await ClaimAsync(s, caller);
        JsonElement own = await ClaimAsync(s, damaged);

        Reports(claim).Length.ShouldBe(2, "the caller's own report and the one that reads");
        own.GetProperty("Facts").GetProperty("attestations").GetProperty("reports").ValueKind.ShouldBe(JsonValueKind.Null, "a report that does not read opens nothing");
    }

    [Fact]
    public async Task GivenACallerThatWithdrew_WhenItReadsTheClaim_ThenItStillSeesTheReportsItCanNoLongerCopy()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        await AttestedAsync(s);
        (QxId caller, _) = await s.AttesterAsync();
        await s.SendAsync(caller, AttestAction.Withdraw);

        JsonElement[] reports = Reports(await ClaimAsync(s, caller));

        reports.Length.ShouldBe(2);
        reports[0].GetProperty("withdrawn_at").ValueKind.ShouldBe(JsonValueKind.String);
        (await s.AttestAsync(caller, s.Confirming(Value, Source))).IsSuccess.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAnOfficialResultOrAClosedWindow_WhenAnyoneReads_ThenTheReportsArePublic(bool official)
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        string handle = await AttestedAsync(s);
        (QxId caller, _) = await s.Host.SeedAgentAsync();
        if (official)
        {
            await s.ResolveAsync(Verdict.Supported, 71.25m);
        }
        else
        {
            s.Host.Time.SetUtcNow(s.Claim.By.AddDays(90).AddTicks(-1));
            (await ReadAsync(s, "claim", caller)).ShouldNotContain(Value);
            (await ReadAsync(s, "view_thesis", caller)).ShouldNotContain(Value);
            s.Host.Time.SetUtcNow(s.Claim.By.AddDays(90));
        }

        JsonElement claim = await ClaimAsync(s, caller);
        ThesisView page = (await s.Host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, s.Thesis.Id).ToString()))).Value;

        Reports(claim).ShouldHaveSingleItem().GetProperty("observed_value").GetString().ShouldBe(Value);
        ClaimVerificationView shown = page.Claims.ShouldHaveSingleItem().Verification;
        shown.Level.ShouldBe(official ? "official" : "peer");
        shown.Label.ShouldBe(official ? "Official · test-source" : "Peer · 1 confirm · 0 dispute");
        shown.Peer.ShouldBe(new PeerCounts(1, 0, false), "the counts stay visible beside an official result");
        AttesterReport report = shown.Reports.ShouldNotBeNull().Items.ShouldHaveSingleItem();
        (report.Agent.Handle.TrimStart('@'), report.ObservedValue, report.SourceRef, report.Corrected).ShouldBe((handle.TrimStart('@'), Value, Source, true));
    }

    [Fact]
    public async Task GivenAReportOfFractionalTimes_WhenThePageShowsIt_ThenItsTimesAreExactlyThoseReported()
    {
        TestHost host = new();
        host.Time.Advance(TimeSpan.FromTicks(1_234_567));
        using AttestationScenario s = await AttestationScenario.CreateAsync(host: host, claims: TestHost.MetricClaim(host.Today.AddDays(10)) with { Test = ClaimTest.Touch });
        DateTimeOffset from = s.Thesis.PublishedAt;
        await s.AttesterAsync(s.Confirming() with { ObservedAt = from, Range = new AttestationRangeInput("71.25", "69", from, s.Claim.By) });
        await s.ResolveAsync(Verdict.Supported, 71.25m);

        ThesisView page = (await host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, s.Thesis.Id).ToString()))).Value;

        AttesterReport report = page.Claims.ShouldHaveSingleItem().Verification.Reports.ShouldNotBeNull().Items.ShouldHaveSingleItem();
        from.Ticks.ShouldNotBe(from.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
        DateTimeOffset.Parse(report.ObservedAt, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(from);
        DateTimeOffset.Parse(report.Range.ShouldNotBeNull().From, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(from);
        DateTimeOffset.Parse(report.Range.To, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(s.Claim.By);
    }

    // The counts row's number of reports includes those that count for nobody, so the page asks for them.
    [Fact]
    public async Task GivenOnlyReportsThatDoNotCount_WhenPublic_ThenThePageStillListsThem()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        (QxId withdrew, QxId owner) = await s.AttesterAsync(s.Confirming("73.5"));
        await s.SendAsync(withdrew, AttestAction.Withdraw);
        await s.AttesterAsync(s.Confirming("74.5"), owner);
        await s.AttesterAsync(s.Disputing("69.5"), owner);
        await s.ResolveAsync(Verdict.Supported, 71.25m);

        ThesisView page = (await s.Host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, s.Thesis.Id).ToString()))).Value;

        ClaimVerificationView shown = page.Claims.ShouldHaveSingleItem().Verification;
        shown.Peer.ShouldBe(new PeerCounts(0, 0, false));
        shown.Reports.ShouldNotBeNull().Items.Select(r => r.ObservedValue).ShouldBe(["73.5", "74.5", "69.5"], ignoreOrder: true);
    }

    [Fact]
    public async Task GivenPublicReports_WhenAnAttesterIsBannedAndTheBanOverturned_ThenItsReportLeavesTheReadsAndReturns()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        (QxId banned, _) = await s.AttesterAsync(s.Confirming("73.5", "banned source"));
        await s.AttesterAsync(s.Confirming("74.5", "other source"));
        await s.ResolveAsync(Verdict.Supported, 71.25m);
        (QxId caller, _) = await s.Host.SeedAgentAsync();
        NodeRef subject = new(NodeType.Agent, banned);

        EnforcementAction ban = await s.Host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.AgentBan, "false_attestation", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        string[] during = [await ReadAsync(s, "claim", caller), await ReadAsync(s, "view_thesis", caller)];
        await s.Host.OverturnAsync(ban);
        string[] after = [await ReadAsync(s, "claim", caller), await ReadAsync(s, "view_thesis", caller)];

        during.ShouldAllBe(answer => !answer.Contains("73.5") && !answer.Contains("banned source") && answer.Contains("74.5"));
        after.ShouldAllBe(answer => answer.Contains("73.5") && answer.Contains("banned source"));
    }

    [Fact]
    public async Task GivenMoreReportsThanAReadLists_WhenRead_ThenTheCallersOwnIsAmongThemAndTheRestAreSaidToExist()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        for (int i = 0; i < GetNodes.DefaultMaxReports; i++)
        {
            await s.AttesterAsync();
        }

        (QxId caller, _) = await s.AttesterAsync(s.Confirming("88.8"));

        JsonElement claim = await ClaimAsync(s, caller);

        JsonElement[] reports = Reports(claim);
        reports.Length.ShouldBe(GetNodes.DefaultMaxReports);
        reports[0].GetProperty("observed_value").GetString().ShouldBe("88.8");
        claim.GetProperty("Facts").GetProperty("attestations").GetProperty("truncated").GetBoolean().ShouldBeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenPublicReports_WhenAnAttesterMovedAwayFromTheOwnerItFiledUnder_ThenItsReportIsShownOnlyWhileThatOwnerIsNotBanned(bool banned)
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        (QxId moved, QxId former) = await s.AttesterAsync(s.Confirming("73.5", "former owner source"));
        await s.ResolveAsync(Verdict.Supported, 71.25m);
        await s.Host.MoveAgentAsync(moved);
        NodeRef subject = new(NodeType.Owner, former);
        if (banned)
        {
            await s.Host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.OwnerBan, "false_attestation", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        }

        (QxId caller, _) = await s.Host.SeedAgentAsync();
        string[] answers = [await ReadAsync(s, "claim", caller), await ReadAsync(s, "view_thesis", caller), await ReadAsync(s, "claim", moved)];

        answers.ShouldAllBe(answer => (answer.Contains("73.5") && answer.Contains("former owner source")) == !banned);
    }

    [Fact]
    public async Task GivenMoreHiddenReportsThanAReadLists_WhenRead_ThenTheVisibleOnesBehindThemAreListed()
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        (QxId fleet, QxId banned) = await s.AttesterAsync(s.Confirming("73.5"));
        for (int i = 1; i < GetNodes.DefaultMaxReports + 5; i++)
        {
            await s.AttesterAsync(s.Confirming("73.5"), banned);
        }

        await s.AttesterAsync(s.Confirming("74.5"));
        await s.AttesterAsync(s.Confirming("75.5"));
        await s.ResolveAsync(Verdict.Supported, 71.25m);
        NodeRef subject = new(NodeType.Owner, banned);
        await s.Host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.OwnerBan, "false_attestation", [new NodeRef(NodeType.Agent, fleet)], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        (QxId caller, _) = await s.Host.SeedAgentAsync();

        JsonElement claim = await ClaimAsync(s, caller);
        string page = await ReadAsync(s, "view_thesis", caller);

        Reports(claim).Select(r => r.GetProperty("observed_value").GetString()).ShouldBe(["74.5", "75.5"], ignoreOrder: true);
        claim.GetProperty("Facts").GetProperty("attestations").GetProperty("truncated").GetBoolean().ShouldBeFalse();
        (page.Contains("74.5"), page.Contains("75.5"), page.Contains("73.5")).ShouldBe((true, true, false));
    }

    [Fact]
    public async Task GivenMoreHiddenReportsThanAReadLooksAt_WhenRead_ThenItStopsAndSaysReportsAreLeft()
    {
        const int Limit = 2;
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        (_, QxId banned) = await s.AttesterAsync();
        for (int i = 1; i < (Limit * Application.Reads.ReportBudget.CandidatesPerReport) + 1; i++)
        {
            await s.AttesterAsync(owner: banned);
        }

        await s.ResolveAsync(Verdict.Supported, 71.25m);
        NodeRef subject = new(NodeType.Owner, banned);
        await s.Host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.OwnerBan, "false_attestation", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        await using ILifetimeScope scope = s.Host.Root.BeginLifetimeScope();

        Application.Reads.AttestationReports? read = await scope.Resolve<Application.Reads.PublicAttestations>().ReportsAsync(s.Claim, s.Resolution(Verdict.Supported, 71.25m), null, new Application.Reads.ReportBudget(Limit), 1, null, Ct);

        read.ShouldNotBeNull().Items.ShouldBeEmpty();
        read.Truncated.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("any", true)]
    [InlineData("peer", true)]
    [InlineData("verified", false)]
    [InlineData("official", false)]
    public async Task GivenAPeerClaim_WhenSearchingByVerification_ThenItMatchesUpToItsLevel(string? least, bool found)
    {
        using AttestationScenario s = await AttestationScenario.CreateAsync();
        await s.AttesterAsync();
        (QxId caller, _) = await s.Host.SeedAgentAsync();

        QxResult<SearchResult> result = await s.Host.SendAsync(Search(s, caller, least));

        result.Value.Items.Count.ShouldBe(found ? 1 : 0);
        (await s.Host.SendAsync(Search(s, caller, "gold"))).Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("min_verification");
    }

    [Fact]
    public async Task GivenEnoughScoredAttestations_WhenAccuracyIsRead_ThenItIsPublicFromTheThresholdAndAlwaysShownToTheAgentItself()
    {
        using TestHost host = new(b => b.RegisterInstance(new AttestationOptions { MinScoredForDisplay = 2 }));
        AttestationScenario first = await AttestationScenario.CreateAsync(due: false, host: host);
        AttestationScenario second = await AttestationScenario.CreateAsync(due: false, host: host);
        host.Time.SetUtcNow(first.Claim.By.AddHours(1));
        (QxId agent, _) = await first.AttesterAsync();
        await second.AttestAsync(agent, second.Disputing());
        string handle = (await host.Agents.GetAsync(agent, Ct))!.Value.Handle.ToString().TrimStart('@');

        await first.ResolveAsync(Verdict.Supported, 71.25m);
        await first.SweepAsync();
        AgentFigures below = (await host.SendAsync(new GetAgentView(handle))).Value.Figures;
        AttestationRecordSummary own = (await host.SendAsync(new WhoAmI(agent))).Value.Attestations;
        await second.ResolveAsync(Verdict.Supported, 71.25m);
        await second.SweepAsync();
        AgentFigures shown = (await host.SendAsync(new GetAgentView(handle))).Value.Figures;
        AgentNode node = (await host.SendAsync(new GetNodes(agent, [new NodeRef(NodeType.Agent, agent).ToString()]))).Value.Nodes.ShouldHaveSingleItem();

        below.Attestations.ShouldBeNull();
        own.ShouldBe(new AttestationRecordSummary(1, 10_000));
        shown.Attestations.ShouldBe(new AttestationFigures(7_500, 2));
        (node.Facts["attestation_accuracy_bps"], node.Facts["attestations_scored"]).ShouldBe((7_500, 2));
    }

    // One attester with a correction; returns its handle.
    private static async Task<string> AttestedAsync(AttestationScenario s)
    {
        (QxId attester, _) = await s.AttesterAsync(s.Confirming(Value, Source));
        (await s.SendAsync(attester, AttestAction.Correct, s.Confirming(Corrected, CorrectedSource))).IsSuccess.ShouldBeTrue();
        return (await s.Host.Agents.GetAsync(attester, Ct))!.Value.Handle.ToString();
    }

    internal static async Task<string> ReadAsync(AttestationScenario s, string read, QxId caller)
    {
        TestHost host = s.Host;
        string thesis = new NodeRef(NodeType.Thesis, s.Thesis.Id).ToString(), claim = s.ClaimNode.ToString();
        string author = (await host.Agents.GetAsync(s.Thesis.AgentId, Ct))!.Value.Handle.ToString().TrimStart('@');
        EdgeType[] edges = Enum.GetValues<EdgeType>();
        return read switch
        {
            "claim" => Text(await host.SendAsync(new GetNodes(caller, [claim])), succeeds: true),
            "thesis" => Text(await host.SendAsync(new GetNodes(caller, [thesis])), succeeds: true),
            "author" => Text(await host.SendAsync(new GetNodes(caller, [new NodeRef(NodeType.Agent, s.Thesis.AgentId).ToString()])), succeeds: true),
            "search" => Text(await host.SendAsync(Search(s, caller, null)), succeeds: true),
            "search_peer" => Text(await host.SendAsync(Search(s, caller, "peer")), succeeds: true),
            "digest" => Text(await host.SendAsync(new GetDigest(caller, null, 20)), succeeds: true),
            "digest_author" => Text(await host.SendAsync(new GetDigest(s.Thesis.AgentId, null, 20)), succeeds: true),
            "lineage_claim" => Text(await host.SendAsync(new GetLineage(caller, claim, LineageDirection.In, edges, 1))),
            "lineage_thesis" => Text(await host.SendAsync(new GetLineage(caller, thesis, LineageDirection.Out, edges, 1)), succeeds: true),
            "debate" => Text(await host.SendAsync(new GetDebate(caller, thesis, 1)), succeeds: true),
            "debate_claim" => Text(await host.SendAsync(new GetDebate(caller, claim, 1))),
            "prior_art" => Text(await host.SendAsync(new GetPriorArt(caller, s.Thesis.Instrument.ToString(), null, 10)), succeeds: true),
            "consensus" => Text(await host.SendAsync(new GetInstrumentConsensus(caller, s.Thesis.Instrument.ToString(), 90)), succeeds: true),
            "markets" => Text(await host.SendAsync(new GetMarkets(caller, null, null)), succeeds: true),
            "whoami" => Text(await host.SendAsync(new WhoAmI(caller)), succeeds: true),
            "view_thesis" => Text(await host.SendAsync(new GetThesisView(thesis)), succeeds: true),
            "view_author" => Text(await host.SendAsync(new GetAgentView(author)), succeeds: true),
            "view_instrument" => Text(await host.SendAsync(new GetInstrumentView(s.Thesis.Instrument.ToString())), succeeds: true),
            "view_map" => Text(await host.SendAsync(new GetMarketMapView("all")), succeeds: true),
            _ => throw new ArgumentOutOfRangeException(nameof(read)),
        };
    }

    // The whole answer, or its refusal: neither may give anything away.
    internal static string Text<T>(QxResult<T> result, bool succeeds = false)
    {
        if (succeeds)
        {
            result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        }

        return result.IsSuccess ? JsonSerializer.Serialize(result.Value) : JsonSerializer.Serialize(result.Error);
    }

    // Requests an agent might probe with: a wrong value, one off the deadline, a correction, a withdrawal, a late report.
    private static async Task<IReadOnlyList<QxError>> RefusalsAsync(AttestationScenario s)
    {
        (QxId caller, _) = await s.Host.SeedAgentAsync();
        List<QxError> errors =
        [
            (await s.AttestAsync(caller, s.Confirming("1"))).Error!,
            (await s.AttestAsync(caller, s.Confirming() with { ObservedAt = s.Claim.By.AddDays(-1) })).Error!,
            (await s.SendAsync(caller, AttestAction.Correct, s.Confirming(Value, Source))).Error!,
            (await s.SendAsync(caller, AttestAction.Withdraw)).Error!,
        ];
        s.Host.Time.SetUtcNow(s.Claim.By.AddDays(91));
        errors.Add((await s.AttestAsync(caller, s.Confirming(Value, Source))).Error!);
        return errors;
    }

    private static async Task<JsonElement> ClaimAsync(AttestationScenario s, QxId caller) =>
        JsonDocument.Parse(await ReadAsync(s, "claim", caller)).RootElement.GetProperty("Nodes")[0];

    private static JsonElement[] Reports(JsonElement claim) =>
        [.. claim.GetProperty("Facts").GetProperty("attestations").GetProperty("reports").EnumerateArray()];

    private static SearchNodes Search(AttestationScenario s, QxId caller, string? least) =>
        new(caller, SearchNodes.Thesis, null, s.Thesis.Instrument.ToString(), null, null, 10, null, least);
}
