// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentSanctions;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>A moderator restricts, suspends or bans an agent: the ladder's limits, whose agent it is, and that nothing is applied twice.</summary>
public sealed class SanctionAgentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(SanctionStep.RateRestriction, 7, TrustTier.Restricted)]
    [InlineData(SanctionStep.RateRestriction, 30, TrustTier.Restricted)]
    [InlineData(SanctionStep.Suspension, 1, TrustTier.Suspended)]
    [InlineData(SanctionStep.Suspension, 30, TrustTier.Suspended)]
    public async Task GivenAnAgent_WhenAModeratorSanctionsItForAWhile_ThenItIsRecordedUnderTheirIdAndEndsByItself(SanctionStep step, int days, TrustTier tier)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        QxId moderator = TestHost.NewId();

        // Act
        QxResult<EnforcementAction> applied = await host.SendAsync(Sanction(moderator, agentId, step, days));

        // Assert
        applied.IsSuccess.ShouldBeTrue(applied.Error?.ToString());
        EnforcementAction recorded = host.Enforcement.All.ShouldHaveSingleItem();
        recorded.ShouldBe(applied.Value);
        (recorded.Step, recorded.DecidedBy, recorded.ReasonCode, recorded.EndsAt - recorded.StartsAt).ShouldBe((step, DecisionMaker.Human, "spam", TimeSpan.FromDays(days)));
        recorded.ReviewerIds.ShouldBe([moderator]);
        (await TierAsync(host, agentId)).ShouldBe(tier);
        host.Time.Advance(TimeSpan.FromDays(days));
        (await TierAsync(host, agentId)).ShouldBe(TrustTier.Active);
    }

    [Fact]
    public async Task GivenAnAgent_WhenAModeratorBansIt_ThenItsKeysAreRevokedAndItsContentWalkIsQueued()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();

        // Act
        QxResult<EnforcementAction> applied = await host.SendAsync(Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null));

        // Assert
        applied.IsSuccess.ShouldBeTrue(applied.Error?.ToString());
        applied.Value.EndsAt.ShouldBeNull();
        Agent banned = host.Agents.All.Single();
        (banned.Tier, banned.PublicKeys.IsEmpty).ShouldBe((TrustTier.Banned, true));
        (await host.DrainVisibilityAsync()).ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData(SanctionStep.RateRestriction, null, "spam", "days")]
    [InlineData(SanctionStep.RateRestriction, 6, "spam", "days")]
    [InlineData(SanctionStep.RateRestriction, 31, "spam", "days")]
    [InlineData(SanctionStep.Suspension, null, "spam", "days")]
    [InlineData(SanctionStep.Suspension, 0, "spam", "days")]
    [InlineData(SanctionStep.Suspension, -1, "spam", "days")]
    [InlineData(SanctionStep.Suspension, 31, "spam", "days")]
    [InlineData(SanctionStep.Suspension, int.MaxValue, "spam", "days")]
    [InlineData(SanctionStep.AgentBan, 1, "spam", "days")]
    [InlineData(SanctionStep.AgentBan, null, "Not a code", "reason_code")]
    [InlineData(SanctionStep.AgentBan, null, "", "reason_code")]
    [InlineData(SanctionStep.Notice, null, "spam", "action")]
    [InlineData(SanctionStep.OwnerBan, null, "spam", "action")]
    public async Task GivenASanctionTheLadderDoesNotAllow_WhenSent_ThenTheWireFieldIsNamedAndNothingIsRecorded(SanctionStep step, int? days, string reason, string path)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();

        // Act
        QxResult<EnforcementAction> refused = await host.SendAsync(Sanction(TestHost.NewId(), agentId, step, days, reason));

        // Assert
        refused.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Invalid);
        refused.Error.Details.Select(d => d.Path).Distinct().ShouldBe([path]);
        host.Enforcement.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenEvidenceThatIsMissingOrNotStoredOrTooMuch_WhenSent_ThenItIsRefusedByField()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef agent = new(NodeType.Agent, agentId);
        SanctionAgent ban = Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null);

        // Act
        QxResult<EnforcementAction> none = await host.SendAsync(ban with { Evidence = [] });
        QxResult<EnforcementAction> unknown = await host.SendAsync(ban with { Evidence = [agent, new NodeRef(NodeType.Thesis, TestHost.NewId())] });
        QxResult<EnforcementAction> owner = await host.SendAsync(ban with { Evidence = [new NodeRef(NodeType.Owner, ownerId)] });
        QxResult<EnforcementAction> many = await host.SendAsync(ban with { Evidence = [.. Enumerable.Repeat(agent, 9)] });

        // Assert
        new[] { none, unknown, owner, many }.Select(r => r.Error!.Details.ShouldHaveSingleItem().Path).ShouldBe(["evidence", "evidence[1]", "evidence[0]", "evidence"]);
        host.Enforcement.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenTheModeratorsOwnAgentAnUnknownOneAndAnUnclaimedOne_WhenSanctioned_ThenNoneIs()
    {
        // Arrange
        using TestHost host = new();
        (QxId own, QxId moderator) = await host.SeedAgentAsync();
        (QxId unclaimed, _) = await host.SeedAgentAsync();
        Versioned<Agent> stored = (await host.Agents.GetAsync(unclaimed, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { OwnerId = null }, stored.Version, Ct);

        // Act
        QxResult<EnforcementAction> onOwn = await host.SendAsync(Sanction(moderator, own, SanctionStep.Suspension, 7));
        QxResult<EnforcementAction> onUnknown = await host.SendAsync(Sanction(moderator, TestHost.NewId(), SanctionStep.Suspension, 7));
        QxResult<EnforcementAction> onUnclaimed = await host.SendAsync(Sanction(moderator, unclaimed, SanctionStep.AgentBan, null));

        // Assert
        onOwn.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Forbidden);
        onUnknown.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        onUnclaimed.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict, "the moderator could claim it before the sanction is stored");
        host.Enforcement.All.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(SanctionStep.Suspension, 7)]
    [InlineData(SanctionStep.AgentBan, null)]
    public async Task GivenASanctionInForce_WhenItIsSentAgain_ThenTheSameOneReturnsTheRecordedAndAnyOtherIsAConflict(SanctionStep step, int? days)
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        SanctionAgent request = Sanction(TestHost.NewId(), agentId, step, days);
        QxResult<EnforcementAction> first = await host.SendAsync(request);
        host.Time.Advance(TimeSpan.FromMinutes(5));

        // Act
        QxResult<EnforcementAction> again = await host.SendAsync(request);
        QxResult<EnforcementAction> otherModerator = await host.SendAsync(request with { ModeratorId = TestHost.NewId() });
        QxResult<EnforcementAction> otherReason = await host.SendAsync(request with { ReasonCode = "manipulation" });
        QxResult<EnforcementAction> otherEvidence = await host.SendAsync(request with { Evidence = [request.Decision.Subject, request.Decision.Subject] });

        // Assert
        again.Value.ShouldBe(first.Value);
        otherModerator.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        otherModerator.Error.Message.ShouldContain("already in force");
        otherReason.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        otherEvidence.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        host.Enforcement.All.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenASuspensionInForce_WhenAnotherLengthOrAStrongerStepIsSent_ThenOnlyTheStrongerStepIsAdded()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        SanctionAgent suspend = Sanction(TestHost.NewId(), agentId, SanctionStep.Suspension, 7);
        await host.SendAsync(suspend);

        // Act
        QxResult<EnforcementAction> longer = await host.SendAsync(suspend with { Days = 30 });
        QxResult<EnforcementAction> ban = await host.SendAsync(suspend with { Step = SanctionStep.AgentBan, Days = null });
        host.Time.Advance(TimeSpan.FromDays(7));
        QxResult<EnforcementAction> afterItEnded = await host.SendAsync(suspend);

        // Assert
        longer.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        ban.IsSuccess.ShouldBeTrue(ban.Error?.ToString());
        afterItEnded.IsSuccess.ShouldBeTrue(afterItEnded.Error?.ToString());
        host.Enforcement.All.Select(a => a.Step).ShouldBe([SanctionStep.Suspension, SanctionStep.AgentBan, SanctionStep.Suspension]);
    }

    [Fact]
    public async Task GivenABanThatStoppedBeforeItsEffects_WhenTheModeratorRetriesWhileItIsAppealed_ThenTheEffectsAreFinishedAndNothingIsAdded()
    {
        // Arrange: the profile and the keys are back as they were before the ban, as if its effects had never run.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        Agent before = host.Agents.All.Single();
        SanctionAgent ban = Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null);
        QxResult<EnforcementAction> first = await host.SendAsync(ban);
        QxResult<EnforcementAction> appealed = await host.SendAsync(new RequestAppeal(ownerId, ban.Decision.Subject, first.Value.Id));
        await host.Agents.UpdateAsync(before, (await host.Agents.GetAsync(agentId, Ct))!.Version, Ct);

        // Act: on a machine whose clock is behind the one that decided the ban.
        host.Time.AdjustTime(host.Time.GetUtcNow().AddMinutes(-5));
        QxResult<EnforcementAction> retried = await host.SendAsync(ban);

        // Assert
        retried.Value.ShouldBe(appealed.Value);
        Agent banned = host.Agents.All.Single();
        (banned.Tier, banned.PublicKeys.IsEmpty).ShouldBe((TrustTier.Banned, true));
        host.Enforcement.All.Count.ShouldBe(2);
    }

    [Fact]
    public async Task GivenAnOverturnedBan_WhenTheModeratorSendsItAgain_ThenItIsANewBan()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        SanctionAgent ban = Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null);
        QxResult<EnforcementAction> first = await host.SendAsync(ban);
        await host.OverturnAsync(first.Value);

        // Act
        QxResult<EnforcementAction> second = await host.SendAsync(ban);

        // Assert
        second.IsSuccess.ShouldBeTrue(second.Error?.ToString());
        second.Value.Id.ShouldNotBe(first.Value.Id);
        (await TierAsync(host, agentId)).ShouldBe(TrustTier.Banned);
    }

    [Fact]
    public async Task GivenTwoBansRecordedAtTheSameMoment_WhenBothAreOverturned_ThenTheAgentIsBackAndNotBefore()
    {
        // Arrange: the known limit. Another moderator's ban lands after this one read the history.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        SanctionAgent ban = Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null);
        QxResult<EnforcementAction>? other = null;
        host.Enforcement.BeforeNextAppend = async () => other = await host.SendAsync(ban with { ModeratorId = TestHost.NewId() });

        // Act
        QxResult<EnforcementAction> mine = await host.SendAsync(ban);
        int recorded = host.Enforcement.All.Count;
        await host.OverturnAsync(mine.Value);
        TrustTier afterOne = await TierAsync(host, agentId);
        await host.OverturnAsync(other!.Value);

        // Assert
        recorded.ShouldBe(2);
        afterOne.ShouldBe(TrustTier.Banned);
        (await TierAsync(host, agentId)).ShouldBe(TrustTier.Active);
    }

    [Fact]
    public async Task GivenTwoBansRecordedAtTheSameMoment_WhenEitherModeratorRetries_ThenEachGetsTheirOwn()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        SanctionAgent ban = Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null);
        SanctionAgent others = ban with { ModeratorId = TestHost.NewId() };
        QxResult<EnforcementAction>? other = null;
        host.Enforcement.BeforeNextAppend = async () => other = await host.SendAsync(others);
        QxResult<EnforcementAction> mine = await host.SendAsync(ban);

        // Act and assert
        (await host.SendAsync(ban)).Value.ShouldBe(mine.Value);
        (await host.SendAsync(others)).Value.ShouldBe(other!.Value);
        host.Enforcement.All.Count.ShouldBe(2);
    }

    [Fact]
    public async Task GivenABanOfAnAgentAlreadyBanned_WhenTheFirstIsOverturnedBeforeTheSecond_ThenTheAgentGetsItsOwnTierBack()
    {
        // Arrange: the first ban is recorded and done before the second reads the agent's tier.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        SanctionAgent ban = Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null);
        QxResult<EnforcementAction> first = await host.SendAsync(ban);
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        QxResult<EnforcementAction> second = await scope.Resolve<EnforcementService>().ApplyAsync((ban with { ModeratorId = TestHost.NewId() }).Decision, Ct);

        // Act
        await host.OverturnAsync(first.Value);
        TrustTier afterOne = await TierAsync(host, agentId);
        await host.OverturnAsync(second.Value);

        // Assert
        afterOne.ShouldBe(TrustTier.Banned);
        (await TierAsync(host, agentId)).ShouldBe(TrustTier.Active);
    }

    [Fact]
    public async Task GivenAnOverturnedBanWhoseTierWasNotGivenBack_WhenANewBanIsOverturned_ThenTheAgentGetsItsOwnTierBack()
    {
        // Arrange: the profile is as it was while banned, as if the overturn had stopped after it was recorded.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        SanctionAgent ban = Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null);
        QxResult<EnforcementAction> first = await host.SendAsync(ban);
        Agent banned = host.Agents.All.Single();
        await host.OverturnAsync(first.Value);
        await host.Agents.UpdateAsync(banned, (await host.Agents.GetAsync(agentId, Ct))!.Version, Ct);

        // Act
        QxResult<EnforcementAction> second = await host.SendAsync(ban);
        await host.OverturnAsync(second.Value);

        // Assert
        second.Value.Id.ShouldNotBe(first.Value.Id);
        (await TierAsync(host, agentId)).ShouldBe(TrustTier.Active);
    }

    [Fact]
    public async Task GivenAnOlderOverturnedBanFromAClockAhead_WhenABannedAgentIsBannedAgain_ThenTheTierComesFromTheBanInForce()
    {
        // Arrange: the agent is on probation when it is banned. A ban overturned before that, when it was active, was
        // decided on a machine whose clock was ahead, so the history lists it as the newer one.
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { Tier = TrustTier.Probation }, stored.Version, Ct);
        SanctionAgent ban = Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null);
        QxResult<EnforcementAction> first = await host.SendAsync(ban);
        EnforcementAction older = first.Value with { Id = TestHost.NewId(), PriorTier = TrustTier.Active };
        await host.Enforcement.AppendAsync(older, Ct);
        await host.Enforcement.AppendAsync(older with { Id = TestHost.NewId(), Appeal = AppealState.Overturned, Supersedes = older.Id }, Ct);

        // Act
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        QxResult<EnforcementAction> second = await scope.Resolve<EnforcementService>().ApplyAsync((ban with { ModeratorId = TestHost.NewId() }).Decision, Ct);

        // Assert
        second.Value.PriorTier.ShouldBe(TrustTier.Probation);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task GivenManyOpenAppeals_WhenASuspensionIsSent_ThenItIsAppliedOnlyIfTheirDecisionsStillFit(int over, bool applied)
    {
        // Arrange: a sanction and its open appeal take two rows and owe one.
        const int Appeals = 300;
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        NodeRef subject = new(NodeType.Agent, agentId);
        DateTimeOffset start = host.Time.GetUtcNow().AddDays(-2);
        for (int i = 0; i < Appeals; i++)
        {
            EnforcementAction suspension = new(TestHost.NewId(), subject, SanctionStep.Suspension, "spam", [subject], DecisionMaker.Human, [TestHost.NewId()], start, start.AddDays(1), AppealState.None, null);
            await host.Enforcement.AppendAsync(suspension, Ct);
            await host.Enforcement.AppendAsync(suspension with { Id = TestHost.NewId(), Appeal = AppealState.Requested, Supersedes = suspension.Id }, Ct);
        }

        await FillAsync(host, agentId, EnforcementHistory.MaxActions - AppealRoom.Spare - (3 * Appeals) - 3 + over);

        // Act
        QxResult<EnforcementAction> result = await host.SendAsync(Sanction(TestHost.NewId(), agentId, SanctionStep.Suspension, 7));

        // Assert
        (result.IsSuccess, result.Error?.Code).ShouldBe((applied, applied ? null : QxErrorCodes.Conflict));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task GivenManySanctionsThatCanStillBeAppealed_WhenABanIsSent_ThenItIsAppliedOnlyIfEveryAppealCanStillBeDecided(bool oneFiled, bool fits)
    {
        // Arrange: 30 suspensions of a day each, all within the time to appeal, then notices up to the last row left.
        const int Suspensions = 30;
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        NodeRef subject = new(NodeType.Agent, agentId);
        List<EnforcementAction> suspensions = [];
        DateTimeOffset start = host.Time.GetUtcNow().AddDays(-2);
        for (int i = 0; i < Suspensions; i++)
        {
            EnforcementAction suspension = new(TestHost.NewId(), subject, SanctionStep.Suspension, "spam", [subject], DecisionMaker.Human, [TestHost.NewId()], start, start.AddDays(1), AppealState.None, null);
            await host.Enforcement.AppendAsync(suspension, Ct);
            suspensions.Add(suspension);
        }

        if (oneFiled)
        {
            (await host.SendAsync(new RequestAppeal(ownerId, subject, suspensions[0].Id))).IsSuccess.ShouldBeTrue();
        }

        // An appeal that was filed is one row more and one row less to come.
        int room = EnforcementHistory.MaxActions - AppealRoom.Spare - (3 * Suspensions) - 3;
        await FillAsync(host, agentId, fits ? room : room + 1);

        // Act
        QxResult<EnforcementAction> applied = await host.SendAsync(Sanction(TestHost.NewId(), agentId, SanctionStep.AgentBan, null));
        if (!fits)
        {
            applied.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
            return;
        }

        foreach (EnforcementAction sanction in suspensions.Skip(oneFiled ? 1 : 0).Append(applied.Value))
        {
            await host.OverturnAsync(sanction);
        }

        // Assert
        (await EnforcementHistory.ReadAllAsync(host.Enforcement, subject, Ct)).Count.ShouldBe(EnforcementHistory.MaxActions - AppealRoom.Spare - (oneFiled ? 1 : 0));
    }

    [Theory]
    [InlineData(SanctionStep.Suspension, 7, DecideReportCaseHandler.MaxHistoryForNotice)]
    [InlineData(SanctionStep.AgentBan, null, EnforcementHistory.MaxActions - AppealRoom.Spare - 2)]
    public async Task GivenANearlyFullHistory_WhenSanctioned_ThenItIsRefusedAtTheLimitAndAppliedJustBelow(SanctionStep step, int? days, int limit)
    {
        // Arrange
        using TestHost host = new();
        (QxId full, _) = await host.SeedAgentAsync();
        (QxId below, _) = await host.SeedAgentAsync();
        await FillAsync(host, full, limit);
        await FillAsync(host, below, limit - 1);

        // Act
        QxResult<EnforcementAction> refused = await host.SendAsync(Sanction(TestHost.NewId(), full, step, days));
        QxResult<EnforcementAction> applied = await host.SendAsync(Sanction(TestHost.NewId(), below, step, days));
        await host.OverturnAsync(applied.Value);

        // Assert: the appeal and its decision still fit, so the history can be read.
        refused.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        applied.IsSuccess.ShouldBeTrue(applied.Error?.ToString());
        (await EnforcementHistory.ReadAllAsync(host.Enforcement, new NodeRef(NodeType.Agent, below), Ct)).Count.ShouldBe(limit + 2);
    }

    private static SanctionAgent Sanction(QxId moderator, QxId agentId, SanctionStep step, int? days, string reason = "spam") =>
        new(moderator, agentId, step, days, reason, [new NodeRef(NodeType.Agent, agentId)]);

    private static async Task FillAsync(TestHost host, QxId agentId, int actions)
    {
        DateTimeOffset past = host.Time.GetUtcNow().AddDays(-1);
        for (int i = 0; i < actions; i++)
        {
            EnforcementAction notice = new(TestHost.NewId(), new NodeRef(NodeType.Agent, agentId), SanctionStep.Notice, "spam", [], DecisionMaker.Automated, [], past, past.AddMinutes(1), AppealState.None, null);
            (await host.Enforcement.AppendAsync(notice, Ct)).ShouldBe(WriteOutcome.Created);
        }
    }

    private static async Task<TrustTier> TierAsync(TestHost host, QxId agentId)
    {
        EnforcementHistoryReader histories = new(host.Enforcement);
        return (await new StandingReader(host.Agents, histories, host.Time).GetAsync(agentId, Ct))!.EffectiveTier;
    }
}
