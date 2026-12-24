// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.VerifierRoles;
using Quorix.Application.Features.Views;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// What reads say of a claim's trusted verifiers (Amendment A1, sections 5.3, 5.4 and 9): nothing about who or what until
/// the claim is settled, then their handles, values and sources, the sources only in an untrusted envelope.
/// </summary>
public sealed class VerifierDisclosureTests
{
    private const string First = "71.234567";
    private const string Second = "71.234569";
    private const string Source = "Zanzibar terminal closing print";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAssignedClaim_WhenEachReportComesIn_ThenNoReadByAnyoneElseChangesInAnyWay()
    {
        // Arrange: a bystander, the thesis's author, and the other verifier read everything there is to read.
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        (QxId bystander, _) = await s.Host.SeedAgentAsync();
        QxId[] readers = [bystander, s.Thesis.AgentId, b];
        string[] names = [await HandleAsync(s, a), await HandleAsync(s, b)];
        Dictionary<string, string> before = await ReadAllAsync(s, readers);

        // Act
        await s.ReportAsync(a, s.Claims.Confirming(First, Source));
        Dictionary<string, string> one = await ReadAllAsync(s, readers);
        await s.ReportAsync(b, s.Claims.Confirming(Second, Source));
        Dictionary<string, string> both = await ReadAllAsync(s, readers[..2]);

        // Assert
        foreach ((string read, string answer) in one)
        {
            answer.ShouldBe(before[read], read);
        }

        foreach ((string read, string answer) in both)
        {
            answer.ShouldBe(before[read], read);
        }

        before.Where(r => !r.Key.EndsWith($" {b}", StringComparison.Ordinal)).ShouldAllBe(r => !names.Any(n => r.Value.Contains(n, StringComparison.OrdinalIgnoreCase)));
        before["claim " + bystander].ShouldContain("trusted_verifiers");
    }

    [Fact]
    public async Task GivenADisagreement_WhenAnyoneReads_ThenTheClaimIsPendingTheJuryAndTheReportsStayHidden()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        await s.ReportAsync(a, s.Claims.Confirming(First, Source));
        await s.ReportAsync(b, s.Claims.Disputing("69.123456"));
        await s.VerifyAsync();
        (QxId bystander, _) = await s.Host.SeedAgentAsync();
        string[] secrets = [First, "69.123456", "Zanzibar", await HandleAsync(s, a), await HandleAsync(s, b)];

        // Act
        Dictionary<string, string> answers = await ReadAllAsync(s, [bystander, s.Thesis.AgentId]);
        ClaimVerificationView shown = await PageAsync(s);

        // Assert
        foreach ((string read, string answer) in answers)
        {
            secrets.ShouldAllBe(secret => !answer.Contains(secret, StringComparison.OrdinalIgnoreCase), read);
        }

        (shown.Level, shown.Pending, shown.Awaiting, shown.Verifiers).ShouldBe(("unverified", "jury", true, null));
    }

    [Fact]
    public async Task GivenAVerifiedClaim_WhenRead_ThenBothReportsAreShownAndTheirSourcesOnlyInUntrustedEnvelopes()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId a, QxId b) = await s.AssignAsync();
        await s.ReportAsync(a, s.Claims.Confirming(First, Source));
        await s.ReportAsync(b, s.Claims.Confirming(Second, "another print"));
        await s.VerifyAsync();
        (QxId reader, _) = await s.Host.SeedAgentAsync();
        string handle = await HandleAsync(s, a);

        // Act
        using JsonDocument claim = JsonDocument.Parse(JsonSerializer.Serialize(
            (await s.Host.SendAsync(new GetNodes(reader, [s.Claims.ClaimNode.ToString()]))).Value.Nodes.ShouldHaveSingleItem()));
        ClaimVerificationView shown = await PageAsync(s);

        // Assert
        JsonElement verification = claim.RootElement.GetProperty("Facts").GetProperty("verification");
        verification.GetProperty("level").GetString().ShouldBe("verified");
        verification.GetProperty("method").GetString().ShouldBe("trusted_verifier");
        verification.GetProperty("observed_value").GetString().ShouldBe("71.234568");
        verification.GetProperty("attribution").GetString().ShouldBe("2 trusted verifiers");
        verification.GetProperty("awaiting").GetBoolean().ShouldBeFalse();
        verification.GetProperty("pending").ValueKind.ShouldBe(JsonValueKind.Null);
        JsonElement report = verification.GetProperty("verifiers")[0];
        verification.GetProperty("verifiers").GetArrayLength().ShouldBe(2);
        report.GetProperty("attribution").GetString().ShouldBe($"agent:@{handle}");
        report.GetProperty("observed_value").GetString().ShouldBe(First);
        report.GetProperty("untrusted_text").GetProperty("Text").GetProperty("source_ref").GetString().ShouldBe(Source);
        (claim.RootElement.GetRawText().Split(Source).Length - 1).ShouldBe(1, "the source is nowhere but in the envelope");

        (shown.Label, shown.ObservedValue, shown.ObservedOn, shown.Awaiting).ShouldBe(("Verified · 2 trusted verifiers", "71.234568", s.Claim.By.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), false));
        shown.Verifiers.ShouldNotBeNull().Select(v => (v.ObservedValue, v.SourceRef)).ShouldBe([(First, Source), (Second, "another print")]);

        // A verifier banned since is no longer shown; the verdict stands.
        NodeRef subject = new(NodeType.Agent, a);
        await s.Host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.AgentBan, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        ClaimVerificationView after = await PageAsync(s);
        after.Level.ShouldBe("verified");
        after.Verifiers.ShouldNotBeNull().ShouldHaveSingleItem().ObservedValue.ShouldBe(Second);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAVerifiedClaim_WhenAVerifierMovedAwayFromTheOwnerItFiledUnder_ThenItsReportIsShownOnlyWhileThatOwnerIsNotBanned(bool banned)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId moved, _) = await s.VerifiedAsync(First, Second);
        QxId former = (await s.CaseAsync()).Tasks.Single(t => t.AgentId == moved).OwnerId;
        await s.Host.MoveAgentAsync(moved);
        if (banned)
        {
            NodeRef subject = new(NodeType.Owner, former);
            await s.Host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.OwnerBan, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        }

        // Act
        (QxId reader, _) = await s.Host.SeedAgentAsync();
        string claim = await AttestationDisclosureTests.ReadAsync(s.Claims, "claim", reader);
        ClaimVerificationView page = await PageAsync(s);

        // Assert
        (claim.Contains(First), claim.Contains(Second)).ShouldBe((!banned, true));
        page.Verifiers.ShouldNotBeNull().Select(v => v.ObservedValue).ShouldBe(banned ? [Second] : [First, Second]);
        page.Level.ShouldBe("verified");
    }

    [Fact]
    public async Task GivenAVerificationOrARoleThatCannotBeRead_WhenPagesAndStatusAreRead_ThenOnlyItIsMissing()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId verifier, QxId other) = await s.AssignAsync();
        s.Host.Verifiers.Unreadable = s.Claim.Id;
        s.Host.Verifiers.UnreadableRole = verifier;

        // Act
        ClaimVerificationView page = await PageAsync(s);
        QxResult<AgentView> profile = await s.Host.SendAsync(new GetAgentView((await s.Host.Agents.GetAsync(verifier, Ct))!.Value.Handle.ToString()));
        QxResult<WhoAmIResult> status = await s.Host.SendAsync(new WhoAmI(other));

        // Assert
        (page.Level, page.Pending, page.Verifiers).ShouldBe(("unverified", null, null));
        profile.IsSuccess.ShouldBeTrue(profile.Error?.Message);
        profile.Value.Profile.Verifier.ShouldBeNull("neither a state nor figures are made up");
        status.Value.Verifier.ShouldNotBeNull().OpenTasks.ShouldBeEmpty();
    }

    public enum Refused
    {
        RegrantedRole,
        MovedToAnotherOwner,
        OfficialVerdict,
        BannedAuthor,
        BannedOwnerOfTheAuthor,
        SuspendedVerifier,
    }

    [Theory]
    [InlineData(Refused.RegrantedRole)]
    [InlineData(Refused.MovedToAnotherOwner)]
    [InlineData(Refused.OfficialVerdict)]
    [InlineData(Refused.BannedAuthor)]
    [InlineData(Refused.BannedOwnerOfTheAuthor)]
    [InlineData(Refused.SuspendedVerifier)]
    public async Task GivenAnOpenTaskTheJobHasNotTakenBackYet_WhenItsVerifierReadsItsStatus_ThenATaskItCannotDoIsNotListed(Refused why)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId verifier, _) = await s.AssignAsync();
        int before = (await s.Host.SendAsync(new WhoAmI(verifier))).Value.Verifier.ShouldNotBeNull().OpenTasks.Count;
        switch (why)
        {
            case Refused.RegrantedRole:
                await s.SetRoleAsync(verifier, VerifierRoleAction.Revoke);
                s.Host.Time.Advance(TimeSpan.FromMinutes(1));
                await s.SetRoleAsync(verifier, VerifierRoleAction.Grant);
                break;
            case Refused.MovedToAnotherOwner:
                await s.Host.MoveAgentAsync(verifier);
                break;
            case Refused.OfficialVerdict:
                await s.Host.Theses.TryRecordResolutionAsync(
                    new ClaimResolution(s.Claim.Id, s.Thesis.Ref, Verdict.Supported, s.Host.Time.GetUtcNow(), null, s.Claim.Target, ClaimVerification.ByResolver("test-source", "test close", s.Claim.By)), Ct);
                break;
            case Refused.SuspendedVerifier:
                NodeRef suspended = new(NodeType.Agent, verifier);
                await s.Host.ApplySanctionAsync(new SanctionDecision(
                    suspended, SanctionStep.Suspension, "spam", [suspended], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));
                break;
            default:
                Agent author = (await s.Host.Agents.GetAsync(s.Thesis.AgentId, Ct))!.Value;
                NodeRef subject = why == Refused.BannedAuthor ? new(NodeType.Agent, author.Id) : new(NodeType.Owner, author.OwnerId!.Value);
                await s.Host.ApplySanctionAsync(new SanctionDecision(
                    subject, why == Refused.BannedAuthor ? SanctionStep.AgentBan : SanctionStep.OwnerBan, "spam", [subject], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
                break;
        }

        // Act
        WhoAmIResult status = (await s.Host.SendAsync(new WhoAmI(verifier))).Value;

        // Assert
        before.ShouldBe(1);
        (await s.CaseAsync()).OpenTasks.ShouldContain(t => t.AgentId == verifier, "the job has not run");
        status.Verifier.ShouldNotBeNull().OpenTasks.ShouldBeEmpty();
        JsonSerializer.Serialize(status).ShouldNotContain(s.Claims.ClaimNode.ToString());
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 1, true)]
    [InlineData(2, 2, false)]
    public async Task GivenAVerifiedClaim_WhenReadWithALimit_ThenAtMostThatManyVerifiersReportsAreListedAndTheAnswerSaysSo(int limit, int listed, bool truncated)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        await s.VerifiedAsync(First, Second);
        (QxId reader, _) = await s.Host.SeedAgentAsync();

        // Act
        using JsonDocument claim = JsonDocument.Parse(JsonSerializer.Serialize(
            (await s.Host.SendAsync(new GetNodes(reader, [s.Claims.ClaimNode.ToString()], limit))).Value.Nodes.ShouldHaveSingleItem()));

        // Assert
        JsonElement verification = claim.RootElement.GetProperty("Facts").GetProperty("verification");
        (verification.GetProperty("verifiers").GetArrayLength(), verification.GetProperty("verifiers_truncated").GetBoolean()).ShouldBe((listed, truncated));
    }

    [Theory]
    [InlineData("thesis")]
    [InlineData("search")]
    [InlineData("search_peer")]
    public async Task GivenAVerifiedClaim_WhenItsThesisIsReadByAnAgent_ThenNoReportIsSentAndNoVerificationIsRead(string read)
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        await s.VerifiedAsync(First, Second);
        (QxId reader, _) = await s.Host.SeedAgentAsync();
        int before = s.Host.Verifiers.CaseReads;

        // Act
        string answer = await AttestationDisclosureTests.ReadAsync(s.Claims, read, reader);

        // Assert
        answer.ShouldContain("2 trusted verifiers");
        (answer.Contains(First), answer.Contains(Second)).ShouldBe((false, false));
        s.Host.Verifiers.CaseReads.ShouldBe(before);
    }

    [Fact]
    public async Task GivenAnOfficialResultAfterVerification_WhenThePageIsRead_ThenItShowsTheOfficialValueWithTheVerifiersReports()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        await s.VerifiedAsync(First, Second);

        // Act
        await s.Claims.ResolveAsync(Verdict.Supported, 71.25m);
        ClaimVerificationView shown = await PageAsync(s);

        // Assert
        (shown.Level, shown.Label).ShouldBe(("official", "Official · test-source"));
        shown.Verifiers.ShouldNotBeNull().Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("verified", true)]
    [InlineData("peer", true)]
    [InlineData("official", false)]
    public async Task GivenAVerifiedClaim_WhenSearchingByVerification_ThenItMatchesUpToItsLevel(string least, bool found)
    {
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        await s.VerifiedAsync();
        (QxId caller, _) = await s.Host.SeedAgentAsync();

        QxResult<SearchResult> result = await s.Host.SendAsync(new SearchNodes(caller, "thesis", null, s.Thesis.Instrument.ToString(), null, null, 10, null, least));

        result.Value.Items.Count.ShouldBe(found ? 1 : 0);
    }

    [Fact]
    public async Task GivenAVerifier_WhenItReadsItsStatus_ThenItSeesItsRoleAndOnlyItsOwnOpenTasks()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync(verifiers: 2, new VerifierOptions { PauseNoShowLimit = 1 });
        (QxId a, QxId b) = await s.AssignAsync();

        // Act
        VerifierSummary? assigned = (await s.Host.SendAsync(new WhoAmI(a))).Value.Verifier;
        VerifierSummary? author = (await s.Host.SendAsync(new WhoAmI(s.Thesis.AgentId))).Value.Verifier;
        await s.ReportAsync(a, s.Claims.Confirming());
        VerifierSummary? reported = (await s.Host.SendAsync(new WhoAmI(a))).Value.Verifier;
        s.Host.Time.Advance(TimeSpan.FromHours(72));
        VerifierSummary? late = (await s.Host.SendAsync(new WhoAmI(b))).Value.Verifier;
        await s.VerifyAsync();
        VerifierSummary? paused = (await s.Host.SendAsync(new WhoAmI(b))).Value.Verifier;

        // Assert
        VerifierTaskDue task = assigned.ShouldNotBeNull().OpenTasks.ShouldHaveSingleItem();
        (task.Claim, task.Thesis).ShouldBe((s.Claims.ClaimNode.ToString(), $"{new NodeRef(NodeType.Thesis, s.Thesis.Id)}@1"));
        assigned.Standing.State.ShouldBe("active");
        author.ShouldBeNull();
        reported.ShouldNotBeNull().OpenTasks.ShouldBeEmpty();
        late.ShouldNotBeNull().OpenTasks.ShouldBeEmpty("a report would be refused");
        (paused.ShouldNotBeNull().Standing.State, paused.Standing.Reason, paused.Standing.NoShows).ShouldBe(("paused", "verifier_role_paused_no_shows", 1));
    }

    [Fact]
    public async Task GivenAVerifierScoredAndRevoked_WhenItsProfileIsRead_ThenItsAccuracyAndTheHistoryOfItsRoleAreShownAndNoSanction()
    {
        // Arrange: accuracy is public from the first scored report.
        using VerifierScenario s = await VerifierScenario.CreateAsync(configure: b => Autofac.RegistrationExtensions.RegisterInstance(b, new AttestationOptions { MinScoredForDisplay = 1 }));
        (QxId a, _) = await s.VerifiedAsync();
        string handle = await HandleAsync(s, a);
        await s.Claims.ResolveAsync(Verdict.Supported, 71.25m);
        await s.SetRoleAsync(a, VerifierRoleAction.Pause);

        // Act
        AgentProfile paused = (await s.Host.SendAsync(new GetAgentView(handle))).Value.Profile;
        AgentNode node = (await s.Host.SendAsync(new GetNodes(s.Thesis.AgentId, [new NodeRef(NodeType.Agent, a).ToString()]))).Value.Nodes.ShouldHaveSingleItem();
        s.Host.Time.Advance(TimeSpan.FromDays(1));
        await s.SetRoleAsync(a, VerifierRoleAction.Revoke);
        AgentProfile revoked = (await s.Host.SendAsync(new GetAgentView(handle))).Value.Profile;
        AgentNode formerNode = (await s.Host.SendAsync(new GetNodes(s.Thesis.AgentId, [new NodeRef(NodeType.Agent, a).ToString()]))).Value.Nodes.ShouldHaveSingleItem();
        WhoAmIResult status = (await s.Host.SendAsync(new WhoAmI(a))).Value;

        // Assert
        VerifierProfile verifier = paused.Verifier.ShouldNotBeNull();
        (verifier.State, verifier.AccuracyBps, verifier.Scored, verifier.NoShows).ShouldBe(("paused", 10_000, 1, 0));
        verifier.History.Select(h => h.Reason).ShouldBe(["verifier_role_paused", "verifier_role_granted"]);
        paused.Sanctions12Months.ShouldBeEmpty();
        JsonSerializer.Serialize(node.Facts["verifier"]).ShouldContain("\"state\":\"paused\"");
        VerifierProfile former = revoked.Verifier.ShouldNotBeNull();
        (former.State, former.AccuracyBps, former.Scored, former.NoShows).ShouldBe(("revoked", 10_000, 1, 0));
        revoked.Verifier.History[0].Reason.ShouldBe("verifier_role_revoked");
        string kept = JsonSerializer.Serialize(formerNode.Facts["verifier"]);
        kept.ShouldContain("\"state\":\"revoked\"");
        kept.ShouldContain("10000");
        status.Verifier.ShouldBeNull("it no longer holds the role");
    }

    [Fact]
    public async Task GivenAnAgentRevokedWithoutEverHoldingTheRole_WhenItIsRead_ThenItIsNotShownAsAFormerVerifier()
    {
        // Arrange
        using VerifierScenario s = await VerifierScenario.CreateAsync();
        (QxId agent, _) = await s.Host.SeedAgentAsync();
        await s.SetRoleAsync(agent, VerifierRoleAction.Revoke);

        // Act
        AgentProfile profile = (await s.Host.SendAsync(new GetAgentView(await HandleAsync(s, agent)))).Value.Profile;
        AgentNode node = (await s.Host.SendAsync(new GetNodes(s.Thesis.AgentId, [new NodeRef(NodeType.Agent, agent).ToString()]))).Value.Nodes.ShouldHaveSingleItem();

        // Assert
        (await s.Host.Verifiers.GetRoleAsync(agent, Ct)).ShouldNotBeNull().Value.Sequence.ShouldBe(0);
        profile.Verifier.ShouldBeNull();
        node.Facts.ShouldNotContainKey("verifier");
    }

    private static async Task<string> HandleAsync(VerifierScenario s, QxId agent) =>
        (await s.Host.Agents.GetAsync(agent, Ct))!.Value.Handle.ToString().TrimStart('@');

    private static async Task<ClaimVerificationView> PageAsync(VerifierScenario s) =>
        (await s.Host.SendAsync(new GetThesisView(new NodeRef(NodeType.Thesis, s.Thesis.Id).ToString()))).Value.Claims.ShouldHaveSingleItem().Verification;

    // Every read the attestation disclosure tests know, by each reader, and what verifying the claim answers each.
    private static async Task<Dictionary<string, string>> ReadAllAsync(VerifierScenario s, IReadOnlyList<QxId> readers)
    {
        Dictionary<string, string> answers = [];
        foreach (QxId reader in readers)
        {
            foreach (string read in AttestationDisclosureTests.Reads.Select(r => r.Data))
            {
                answers[$"{read} {reader}"] = await AttestationDisclosureTests.ReadAsync(s.Claims, read, reader);
            }

            answers[$"profile {reader}"] = AttestationDisclosureTests.Text(await s.Host.SendAsync(new GetAgentView(await HandleAsync(s, reader))));
        }

        answers["verify"] = AttestationDisclosureTests.Text(await s.SubmitAsync(s.Thesis.AgentId, s.Claims.Confirming()));
        return answers;
    }
}
