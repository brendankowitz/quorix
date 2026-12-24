// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Endorse;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.VerifierRoles;
using Quorix.Application.Features.VoteRelevance;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Verifiers;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>The trusted verifier role: only the operator gives it, every change is one ledger entry, and its holder only verifies.</summary>
public sealed class VerifierRoleTests
{
    private const string OperatorName = "github:quorix-operator";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAgent_WhenTheOperatorChangesTheRole_ThenEachChangeIsOneLedgerEntryThatNamesNoOperatorAndSanctionsNothing()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        List<VerifierRoleChange> changes = [];

        // Act: each request twice, as a re-run would.
        long order = 0;
        foreach (VerifierRoleAction action in new[] { VerifierRoleAction.Grant, VerifierRoleAction.Pause, VerifierRoleAction.Reinstate, VerifierRoleAction.Revoke, VerifierRoleAction.Grant })
        {
            host.Time.Advance(TimeSpan.FromHours(1));
            changes.Add((await SetAsync(host, agent, action, ++order)).Value);
            (await SetAsync(host, agent, action, order)).Value.Changed.ShouldBeFalse();
            (await SetAsync(host, agent, action, ++order)).Value.Changed.ShouldBeFalse();
        }

        // Assert
        changes.ShouldAllBe(c => c.Changed);
        changes.Select(c => c.State).ShouldBe([VerifierRoleState.Active, VerifierRoleState.Paused, VerifierRoleState.Active, VerifierRoleState.Revoked, VerifierRoleState.Active]);
        IReadOnlyList<EnforcementAction> ledger = host.Enforcement.All;
        ledger.Select(a => a.ReasonCode).ShouldBe(
            ["verifier_role_granted", "verifier_role_paused", "verifier_role_reinstated", "verifier_role_revoked", "verifier_role_granted"]);
        ledger.ShouldAllBe(a => a.DecidedBy == DecisionMaker.Operator && a.Step == SanctionStep.Notice && a.Subject == new NodeRef(NodeType.Agent, agent) && !a.IsInForceAt(a.StartsAt) && a.RulesVersion == TestHost.RulesVersion);
        ledger.Select(a => a.Id).ShouldBeInOrder();
        System.Text.Json.JsonSerializer.Serialize(ledger).ShouldNotContain("quorix-operator");
        Page<StoredEnforcementListEntry> listed = await host.EnforcementList.ListAsync(TestHost.Start.AddDays(-7), TestHost.Start.AddDays(14), 100, null, Ct);
        listed.Items.Select(i => i.Entry.ShouldNotBeNull().ActionId).Order().ShouldBe(ledger.Select(a => a.Id), "the public ledger lists each change once");
    }

    [Fact]
    public async Task GivenARevocation_WhenAnOlderGrantArrivesAfterIt_ThenItIsOutOfDateEvenIfTheAgentNeverHadTheRole()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        (await SetAsync(host, agent, VerifierRoleAction.Revoke, 8)).Value.ShouldBe(new VerifierRoleChange(agent, VerifierRoleState.Revoked, false));

        // Act
        QxResult<VerifierRoleChange> late = await SetAsync(host, agent, VerifierRoleAction.Grant, 7);
        QxResult<VerifierRoleChange> newer = await SetAsync(host, agent, VerifierRoleAction.Grant, 9);

        // Assert
        late.Error.ShouldNotBeNull().Message.ShouldContain("out of date");
        newer.Value.Changed.ShouldBeTrue();
        host.Enforcement.All.ShouldHaveSingleItem().ReasonCode.ShouldBe("verifier_role_granted");
    }

    [Fact]
    public async Task GivenACrashAfterTheRoleRow_WhenTheRoleChangesAgain_ThenBothEntriesAreInTheLedgerOnceAndInOrder()
    {
        // Arrange: the grant's run stops before its ledger entry.
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        host.Enforcement.BeforeNextAppend = () => throw new InvalidOperationException("crash");
        await Should.ThrowAsync<InvalidOperationException>(() => SetAsync(host, agent, VerifierRoleAction.Grant, 1));
        host.Enforcement.All.ShouldBeEmpty();

        // Act
        QxResult<VerifierRoleChange> revoked = await SetAsync(host, agent, VerifierRoleAction.Revoke, 2);

        // Assert: within the same clock tick, yet in order and apart.
        revoked.IsSuccess.ShouldBeTrue();
        host.Enforcement.All.Select(a => a.ReasonCode).ShouldBe(["verifier_role_granted", "verifier_role_revoked"]);
        host.Enforcement.All[1].StartsAt.ShouldBeGreaterThan(host.Enforcement.All[0].StartsAt);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task GivenOtherActionsUnderTheEntrysFirstIds_WhenTheRoleChangesAndTheRunIsRepeated_ThenTheEntryIsWrittenOnceUnderTheNext(int taken)
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        IReadOnlyList<EnforcementAction> others = await TakeIdsAsync(host, agent, taken);

        // Act: the grant, the same request again, and the job.
        (await SetAsync(host, agent, VerifierRoleAction.Grant, 1)).IsSuccess.ShouldBeTrue();
        (await SetAsync(host, agent, VerifierRoleAction.Grant, 1)).IsSuccess.ShouldBeTrue();
        await host.SendAsync(new VerifyClaims());

        // Assert
        host.Enforcement.All.Take(taken).ShouldBe(others);
        EnforcementAction entry = host.Enforcement.All.Skip(taken).ShouldHaveSingleItem();
        (entry.Subject.Id, entry.ReasonCode).ShouldBe((agent, "verifier_role_granted"));
    }

    [Fact]
    public async Task GivenAStopBetweenTwoIds_WhenTheRunIsRepeated_ThenTheEntryIsWrittenOnce()
    {
        // Arrange: the first ID is refused, and the run stops before it tries the second.
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        await TakeIdsAsync(host, agent, 1);
        host.Enforcement.BeforeNextAppend = () =>
        {
            host.Enforcement.BeforeNextAppend = () => throw new TimeoutException("stopped");
            return Task.CompletedTask;
        };
        await Should.ThrowAsync<TimeoutException>(() => SetAsync(host, agent, VerifierRoleAction.Grant, 1));
        host.Enforcement.All.Count.ShouldBe(1);

        // Act
        await host.SendAsync(new VerifyClaims());
        await host.SendAsync(new VerifyClaims());

        // Assert
        host.Enforcement.All.Count(a => a.ReasonCode == "verifier_role_granted").ShouldBe(1);
    }

    [Fact]
    public async Task GivenManyRoleChanges_WhenRecorded_ThenNoEntryHasAnIdAGeneratorCanProduce()
    {
        // Arrange
        using TestHost host = new();
        foreach (int i in Enumerable.Range(0, 20))
        {
            (QxId agent, _) = await host.SeedAgentAsync();

            // Act
            await SetAsync(host, agent, VerifierRoleAction.Grant, 1);
            await SetAsync(host, agent, VerifierRoleAction.Pause, 2);
        }

        // Assert: a generator refuses the instance every entry has, whatever leases it (GivenAnInstanceIdOutsideAGeneratorsRange).
        host.Enforcement.All.Count.ShouldBe(40);
        host.Enforcement.All.ShouldAllBe(a => a.Id.Instance == QxId.DerivedInstance);
        host.Enforcement.All.Select(a => a.Id).ShouldBeUnique();
        Should.Throw<ArgumentOutOfRangeException>(() => new InstanceSlotLease("qxid", QxId.DerivedInstance, "holder", host.Time.GetUtcNow()));
        Should.Throw<ArgumentOutOfRangeException>(() => new QxIdGeneratorOptions { InstanceId = QxId.DerivedInstance });
    }

    // Stores other actions under the first IDs a grant made now would use.
    private static async Task<IReadOnlyList<EnforcementAction>> TakeIdsAsync(TestHost host, QxId agent, int count)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        VerifierRole granted = new(agent, VerifierRoleState.Active, "verifier_role_granted", now, "github:quorix-operator", 1, 1, now, now, TestHost.RulesVersion);
        NodeRef other = new(NodeType.Agent, TestHost.NewId());
        for (int attempt = 0; attempt < count; attempt++)
        {
            await host.Enforcement.AppendAsync(VerifierRoleChanges.EntryOf(granted, attempt) with { Subject = other, ReasonCode = "spam" }, TestContext.Current.CancellationToken);
        }

        return host.Enforcement.All;
    }

    [Fact]
    public async Task GivenTwoOperatorsAtOnce_WhenOneSavesFirst_ThenTheOtherReadsAgainAndTheLaterOrderDecides()
    {
        // Arrange: a revocation lands between the pause's read and its write.
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        await SetAsync(host, agent, VerifierRoleAction.Grant, 1);
        host.Verifiers.BeforeWrite = async _ =>
        {
            host.Verifiers.BeforeWrite = null;
            (await SetAsync(host, agent, VerifierRoleAction.Revoke, 3)).IsSuccess.ShouldBeTrue();
        };

        // Act
        QxResult<VerifierRoleChange> paused = await SetAsync(host, agent, VerifierRoleAction.Pause, 2);

        // Assert
        paused.Error.ShouldNotBeNull().Message.ShouldContain("out of date");
        (await host.Verifiers.GetRoleAsync(agent, Ct)).ShouldNotBeNull().Value.State.ShouldBe(VerifierRoleState.Revoked);
        host.Enforcement.All.Select(a => a.ReasonCode).ShouldBe(["verifier_role_granted", "verifier_role_revoked"]);
    }

    [Fact]
    public async Task GivenAgentsThatMayNotHoldTheRole_WhenGranted_ThenEachIsRefusedAndNothingIsStored()
    {
        // Arrange
        using TestHost host = new();
        (QxId suspended, _) = await host.SeedAgentAsync();
        (QxId banned, _) = await host.SeedAgentAsync();
        (QxId dishonest, _) = await host.SeedAgentAsync();
        (QxId cleared, _) = await host.SeedAgentAsync();
        QxId reviewer = TestHost.NewId();
        await ApplyAsync(host, banned, SanctionStep.AgentBan, "spam", null, reviewer, TestHost.NewId());
        await ApplyAsync(host, dishonest, SanctionStep.RateRestriction, "false_attestation", TimeSpan.FromDays(7), reviewer);
        EnforcementAction mistaken = await ApplyAsync(host, cleared, SanctionStep.RateRestriction, "false_attestation", TimeSpan.FromDays(7), reviewer);
        await host.OverturnAsync(mistaken);
        host.Time.Advance(TimeSpan.FromDays(8));
        await ApplyAsync(host, suspended, SanctionStep.Suspension, "spam", TimeSpan.FromDays(3), reviewer);

        // Act and assert
        foreach ((QxId agent, string says) in new[] { (suspended, "suspended"), (banned, "banned"), (dishonest, "false attestation"), (TestHost.NewId(), "No agent") })
        {
            (await SetAsync(host, agent, VerifierRoleAction.Grant, 1)).Error.ShouldNotBeNull().Message.ShouldContain(says);
            (await host.Verifiers.GetRoleAsync(agent, Ct)).ShouldBeNull();
        }

        (await SetAsync(host, cleared, VerifierRoleAction.Grant, 1)).IsSuccess.ShouldBeTrue("an overturned sanction bars nothing");
    }

    [Fact]
    public async Task GivenARoleChangeAndASanction_WhenTheOwnerReadsItsAccount_ThenOnlyTheSanctionIsListedAsOne()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, QxId owner) = await host.SeedAgentAsync();
        (await SetAsync(host, agent, VerifierRoleAction.Grant, 1)).IsSuccess.ShouldBeTrue();
        EnforcementAction notice = await ApplyAsync(host, agent, SanctionStep.Notice, "spam", null, TestHost.NewId());

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(owner))).Value;

        // Assert
        account.Sanctions.ShouldHaveSingleItem().Id.ShouldBe(notice.Id);
    }

    [Theory]
    [InlineData(VerifierRoleAction.Pause)]
    [InlineData(VerifierRoleAction.Reinstate)]
    public async Task GivenAnAgentWithoutTheRole_WhenPausedOrReinstated_ThenItIsRefused(VerifierRoleAction action)
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();

        // Act and assert
        (await SetAsync(host, agent, action, 1)).Error.ShouldNotBeNull().Message.ShouldContain("does not hold");
        host.Enforcement.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnUnknownAction_WhenSent_ThenItIsRefusedAndNothingIsStored()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();

        // Act and assert
        (await SetAsync(host, agent, (VerifierRoleAction)9, 1)).Error.ShouldNotBeNull().Details.ShouldHaveSingleItem().Path.ShouldBe("action");
        (await host.Verifiers.GetRoleAsync(agent, TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAPausedVerifier_WhenGrantedAgain_ThenTheOperatorIsToldToReinstate()
    {
        // Arrange
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        await SetAsync(host, agent, VerifierRoleAction.Grant, 1);
        await SetAsync(host, agent, VerifierRoleAction.Pause, 2);

        // Act and assert
        (await SetAsync(host, agent, VerifierRoleAction.Grant, 3)).Error.ShouldNotBeNull().Message.ShouldContain("Reinstate");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAVerifier_WhenItWrites_ThenOnlyReportsAreAcceptedUntilTheRoleIsRevoked(bool paused)
    {
        // Arrange
        using TestHost host = new();
        (QxId author, QxId authorOwner) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(author, authorOwner);
        QxId thesis = (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(strategy)))).Value.Node.Id;
        NodeRef target = new(NodeType.Thesis, thesis);
        (QxId verifier, _) = await host.SeedAgentAsync();
        await SetAsync(host, verifier, VerifierRoleAction.Grant, 1);
        if (paused)
        {
            await SetAsync(host, verifier, VerifierRoleAction.Pause, 2);
        }

        // Act
        QxError? publish = (await host.SendAsync(new PublishThesis(verifier, TestHost.Ko, host.Thesis(strategy)))).Error;
        QxError? endorse = (await host.SendAsync(new Endorse(verifier, target, 1))).Error;
        QxError? vote = (await host.SendAsync(new VoteRelevance(verifier, target, Context.Any, RelevanceVoteKind.Applies, null))).Error;
        QxResult<ReportFiled> report = await host.SendAsync(new Report(verifier, target, Quorix.Domain.Storage.ReportReason.Spam, null));
        QxResult<WhoAmIResult> read = await host.SendAsync(new WhoAmI(verifier));
        await SetAsync(host, verifier, VerifierRoleAction.Revoke, 3);
        QxResult<Quorix.Application.Writes.WriteReceipt> after = await host.SendAsync(new PublishThesis(verifier, TestHost.Ko, host.Thesis(strategy)));

        // Assert
        new[] { publish, endorse, vote }.ShouldAllBe(e => e!.Code == QxErrorCodes.Forbidden && e.Message.Contains("trusted verifier", StringComparison.Ordinal));
        report.IsSuccess.ShouldBeTrue(report.Error?.Message);
        read.IsSuccess.ShouldBeTrue();
        after.IsSuccess.ShouldBeTrue(after.Error?.Message);
    }

    [Fact]
    public void GivenEveryAgentWrite_WhenListed_ThenAVerifierMaySendOnlyThese()
    {
        // Act
        string[] allowed = [.. typeof(IAgentWrite).Assembly.GetTypes().Where(t => t.IsClass && typeof(IVerifierMaySend).IsAssignableFrom(t)).Select(t => t.Name).Order()];

        // Assert
        allowed.ShouldBe(["Report", "SubmitVerification"]);
    }

    private static Task<QxResult<VerifierRoleChange>> SetAsync(TestHost host, QxId agent, VerifierRoleAction action, long order) =>
        host.SendAsync(new SetVerifierRole(agent, action, OperatorName, order));

    private static Task<EnforcementAction> ApplyAsync(TestHost host, QxId agent, SanctionStep step, string reason, TimeSpan? duration, params QxId[] reviewers) =>
        host.ApplySanctionAsync(new SanctionDecision(new NodeRef(NodeType.Agent, agent), step, reason, [new NodeRef(NodeType.Agent, agent)], DecisionMaker.Human, [.. reviewers], duration));
}
