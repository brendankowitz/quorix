// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.Views;
using Quorix.Application.Views;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Features.ReviewTrustTier;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Content;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

public sealed class ContentQuarantineAppealTests
{
    private const string Unsure = "The rumour is the numbers leaked early.";

    [Fact]
    public async Task GivenAQuarantinedThesis_WhenTheCurrentOwnerAppeals_ThenTheAppealOpensAndAStrangerReadsItAsMissing()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);

        // Act
        QxResult<EnforcementAction> stranger = await host.SendAsync(new RequestAppeal(TestHost.NewId(), thesis, actionId));
        QxResult<EnforcementAction> missing = await host.SendAsync(new RequestAppeal(ownerId, new NodeRef(NodeType.Thesis, TestHost.NewId()), actionId));
        QxResult<EnforcementAction> owner = await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));
        QxResult<EnforcementAction> again = await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));

        // Assert
        stranger.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        missing.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        stranger.Error.Message.ShouldBe(missing.Error.Message);
        owner.IsSuccess.ShouldBeTrue(owner.Error?.ToString());
        owner.Value.Appeal.ShouldBe(AppealState.Requested);
        again.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        agentId.ShouldNotBe(ownerId);
    }

    [Fact]
    public async Task GivenAnAgentClaimedAgain_WhenTheContentQuarantineIsAppealed_ThenOnlyTheCurrentOwnerMayAppeal()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId previousOwner, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        QxId currentOwner = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(currentOwner, "Later owner", IdentityVerified: false, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        Agent agent = host.Agents.All.Single(a => a.Id == agentId);
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!;
        (await host.Agents.UpdateAsync(agent.WithOwner(currentOwner, host.Time.GetUtcNow()), stored.Version, TestContext.Current.CancellationToken)).Status.ShouldBe(ConditionalWriteStatus.Updated);

        // Act
        QxResult<EnforcementAction> previous = await host.SendAsync(new RequestAppeal(previousOwner, thesis, actionId));
        OwnerAccountView previousAccount = (await host.SendAsync(new GetOwnerAccount(previousOwner))).Value;
        OwnerAccountView currentAccount = (await host.SendAsync(new GetOwnerAccount(currentOwner))).Value;
        QxResult<EnforcementAction> current = await host.SendAsync(new RequestAppeal(currentOwner, thesis, actionId));

        // Assert
        previous.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        previousAccount.ContentQuarantines.ShouldBeEmpty();
        currentAccount.ContentQuarantines.ShouldHaveSingleItem().ActionId.ShouldBe(actionId);
        current.IsSuccess.ShouldBeTrue(current.Error?.ToString());
    }

    [Fact]
    public async Task GivenAModeratorWhoOwnsTheAuthor_WhenTheyDecideTheContentAppeal_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));

        // Act
        QxResult<EnforcementAction> own = await host.SendAsync(new DecideAppeal(ownerId, thesis, actionId, Overturn: true));
        QxResult<EnforcementAction> other = await host.SendAsync(new DecideAppeal(TestHost.NewId(), thesis, actionId, Overturn: false));

        // Assert
        own.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Forbidden);
        other.IsSuccess.ShouldBeTrue(other.Error?.ToString());
        other.Value.Appeal.ShouldBe(AppealState.Upheld);
        other.Value.EndsAt.ShouldBe(host.Enforcement.All.Single(a => a.Id == actionId).EndsAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenContentWhoseAuthorCannotBeTold_WhenAModeratorDecidesTheAppeal_ThenNobodyCanUntilItReadsAgain(bool ownCase)
    {
        // Arrange: the quarantined version is stored, and only the row that names its author is gone.
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));
        QxId moderator = ownCase ? ownerId : TestHost.NewId();
        host.Theses.HeadLost = id => id == thesis.Id;

        // Act
        QxResult<EnforcementAction> lost = await host.SendAsync(new DecideAppeal(moderator, thesis, actionId, Overturn: true));
        AppealState between = CurrentQuarantine(host, thesis).Appeal;
        host.Theses.HeadLost = null;
        QxResult<EnforcementAction> read = await host.SendAsync(new DecideAppeal(moderator, thesis, actionId, Overturn: true));

        // Assert
        lost.Error.ShouldNotBeNull().Code.ShouldBe(ownCase ? QxErrorCodes.Forbidden : QxErrorCodes.Conflict, "the version still names the owner it was filed under");
        between.ShouldBe(AppealState.Requested);
        (read.Error?.Code).ShouldBe(ownCase ? QxErrorCodes.Forbidden : null);
    }

    [Fact]
    public async Task GivenABannedAuthor_WhenTheOwnerAppealsTheContentQuarantine_ThenTheAppealOpens()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        NodeRef agent = new(NodeType.Agent, agentId);
        await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));

        // Act
        QxResult<EnforcementAction> appeal = await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));

        // Assert
        appeal.IsSuccess.ShouldBeTrue(appeal.Error?.ToString());
    }

    [Fact]
    public async Task GivenAnUnclaimedAuthor_WhenItsContentQuarantineIsAppealed_ThenItReadsAsMissing()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        Agent agent = host.Agents.All.Single(a => a.Id == agentId);
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!;
        await host.Agents.UpdateAsync(agent with { OwnerId = null }, stored.Version, TestContext.Current.CancellationToken);

        // Act
        QxResult<EnforcementAction> appeal = await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));

        // Assert
        appeal.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
    }

    [Fact]
    public async Task GivenAQuarantinedThesis_WhenTheOwnerReadsTheAccount_ThenTheQuarantineIsListedUntilItIsAppealed()
    {
        // Arrange
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);

        // Act
        OwnerAccountView before = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));
        OwnerAccountView after = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        // Assert
        ContentQuarantineListing listed = before.ContentQuarantines.ShouldHaveSingleItem();
        listed.Subject.ShouldBe(thesis);
        listed.ActionId.ShouldBe(actionId);
        listed.TextVisible.ShouldBeFalse();
        before.MoreContentQuarantines.ShouldBeFalse();
        ContentQuarantineListing appealed = after.ContentQuarantines.ShouldHaveSingleItem();
        appealed.ActionId.ShouldBe(actionId);
        appealed.Appeal.ShouldBe(AppealState.Requested);
    }

    [Fact]
    public async Task GivenAnExpiredQuarantine_WhenTheOwnerReadsTheAccount_ThenThePageSaysTheTextIsVisibleAndTheAppealStillOpens()
    {
        // Arrange
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        host.Time.Advance(TimeSpan.FromDays(8));

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        QxResult<EnforcementAction> appeal = await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));

        // Assert
        account.ContentQuarantines.ShouldHaveSingleItem().TextVisible.ShouldBeTrue();
        appeal.IsSuccess.ShouldBeTrue(appeal.Error?.ToString());
    }

    [Fact]
    public async Task GivenAQuarantinedWriteThatLosesItsHomeWrite_WhenTheOwnerReadsTheAccount_ThenThePointerIsNotListed()
    {
        // Arrange: the pointer is written before the home write, and the lost write withdraws the quarantine.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        host.Theses.ConflictNextPublish = true;
        QxResult<WriteReceipt> lost = await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = Unsure }));
        lost.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        AcceptedWrite message = host.Accepted.Enqueued.Single().Message;

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        Page<ContentQuarantinePointer> pointers = await host.ContentQuarantines.ListSinceAsync(agentId, host.Time.GetUtcNow().AddDays(-30), 10, null, TestContext.Current.CancellationToken);

        // Assert: the pointer may stay, and the account page does not list a quarantine whose node is missing.
        pointers.Items.ShouldHaveSingleItem().Subject.ShouldBe(message.Node);
        account.ContentQuarantines.ShouldBeEmpty();
        CurrentQuarantine(host, message.Node).IsInForceAt(host.Time.GetUtcNow()).ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAPointerToAnotherAgentsThesis_WhenTheOwnerReadsTheAccount_ThenThatRowIsLeftOut()
    {
        // Arrange
        using TestHost host = new();
        (QxId reader, QxId readerOwner) = await host.SeedAgentAsync();
        (_, _, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(reader, actionId, thesis, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(readerOwner))).Value;

        // Assert
        account.ContentQuarantines.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnUpheldContentQuarantine_WhenTheTrustTierIsReviewed_ThenTheAgentsOwnHistoryIsUnchanged()
    {
        // Arrange: upholding records a human decision, and IsUpheldViolation counts a human-decided quarantine.
        // ReviewTrustTier reads only the agent's own history, so a content action must not reach it.
        using TestHost host = new();
        (QxId agentId, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host, TrustTier.Active);
        await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));
        EnforcementAction upheld = (await host.SendAsync(new DecideAppeal(TestHost.NewId(), thesis, actionId, Overturn: false))).Value;

        // Act
        QxResult<TrustTierReview> review = await host.SendAsync(new ReviewTrustTier(agentId));

        // Assert
        TrustTierPolicy.IsUpheldViolation(upheld).ShouldBeTrue();
        upheld.Subject.ShouldBe(thesis);
        review.IsSuccess.ShouldBeTrue(review.Error?.ToString());
        review.Value.Record.LastUpheldViolationAt.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAQuarantineWithNoPointer_WhenTheRebuildRuns_ThenTheAccountPageListsIt()
    {
        // Arrange: a sanction applied without the write path has no pointer, as for quarantines from before the pointer existed.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        EnforcementAction quarantine = await host.ApplySanctionAsync(new SanctionDecision(published.Node, SanctionStep.ContentQuarantine, "spam", [published.Node], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        (await host.SendAsync(new GetOwnerAccount(ownerId))).Value.ContentQuarantines.ShouldBeEmpty();

        // Act
        JobRun run = (await host.SendAsync(new RebuildQuarantinePointers())).Value;
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        JobRun again = (await host.SendAsync(new RebuildQuarantinePointers())).Value;

        // Assert
        run.Finished.ShouldBeTrue();
        account.ContentQuarantines.ShouldHaveSingleItem().ActionId.ShouldBe(quarantine.Id);
        again.Processed.ShouldBe(0);
    }

    [Fact]
    public async Task GivenEmptyEnforcementPages_WhenTheQuarantineRebuildRuns_ThenItStopsAtThePageBudgetAndResumes()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        EnforcementAction quarantine = await host.ApplySanctionAsync(new SanctionDecision(published.Node, SanctionStep.ContentQuarantine, "spam", [published.Node], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        host.Enforcement.EmptyPages = RebuildQuarantinePointersHandler.MaxPagesPerRun + 2;

        JobRun first = (await host.SendAsync(new RebuildQuarantinePointers())).Value;
        int reads = host.Enforcement.ListAllReads;
        JobRun second = (await host.SendAsync(new RebuildQuarantinePointers())).Value;

        first.Finished.ShouldBeFalse();
        reads.ShouldBe(RebuildQuarantinePointersHandler.MaxPagesPerRun);
        second.Finished.ShouldBeTrue();
        (await host.ContentQuarantines.ListSinceAsync(agentId, host.Time.GetUtcNow().AddDays(-30), 10, null, TestContext.Current.CancellationToken)).Items.ShouldHaveSingleItem().ActionId.ShouldBe(quarantine.Id);
    }

    [Fact]
    public async Task GivenPartialEnforcementPages_WhenTheQuarantineRebuildRuns_ThenItStopsAtExactlyItsActionBudget()
    {
        using TestHost host = new();
        for (int i = 0; i < RebuildQuarantinePointersHandler.MaxPerRun + 100; i++)
        {
            NodeRef agent = new(NodeType.Agent, TestHost.NewId());
            await host.Enforcement.AppendAsync(new EnforcementAction(TestHost.NewId(), agent, SanctionStep.Notice, "spam", [agent], DecisionMaker.Automated, [], host.Time.GetUtcNow(), null, AppealState.None, null), TestContext.Current.CancellationToken);
        }

        host.Enforcement.ListAllPageCap = 99;

        JobRun first = (await host.SendAsync(new RebuildQuarantinePointers())).Value;
        string? position = (await host.Checkpoints.GetAsync(RebuildQuarantinePointersHandler.Job, TestContext.Current.CancellationToken))!.Value;
        JobRun second = (await host.SendAsync(new RebuildQuarantinePointers())).Value;

        // The fake store's position is the number of actions already read.
        first.Finished.ShouldBeFalse();
        position.ShouldBe($"{RebuildQuarantinePointersHandler.MaxPerRun}");
        second.Finished.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenAConflictingPointer_WhenTheQuarantineRebuildRuns_ThenThatActionIsSkippedAndTheRestAreInserted()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt first = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        WriteReceipt second = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "A second clean thesis summary." }))).Value;
        EnforcementAction conflict = await host.ApplySanctionAsync(new SanctionDecision(first.Node, SanctionStep.ContentQuarantine, "spam", [first.Node], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        EnforcementAction other = await host.ApplySanctionAsync(new SanctionDecision(second.Node, SanctionStep.ContentQuarantine, "spam", [second.Node], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(agentId, conflict.Id, second.Node, conflict.StartsAt), TestContext.Current.CancellationToken);

        JobRun run = (await host.SendAsync(new RebuildQuarantinePointers())).Value;
        Page<ContentQuarantinePointer> pointers = await host.ContentQuarantines.ListSinceAsync(agentId, host.Time.GetUtcNow().AddDays(-30), 10, null, TestContext.Current.CancellationToken);

        run.Finished.ShouldBeTrue();
        pointers.Items.ShouldContain(pointer => pointer.ActionId == other.Id);
        pointers.Items.ShouldContain(pointer => pointer.ActionId == conflict.Id && pointer.Subject == second.Node);
    }

    [Fact]
    public async Task GivenAQuarantinedThesis_WhenAModeratorOpensIt_ThenTheAuthorTextIsReturnedUntrusted()
    {
        // Arrange
        using TestHost host = new();
        (_, _, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);

        // Act
        QxResult<QuarantinedContent> content = await host.SendAsync(new GetQuarantinedContent(thesis, actionId));
        QxResult<QuarantinedContent> agent = await host.SendAsync(new GetQuarantinedContent(new NodeRef(NodeType.Agent, TestHost.NewId()), actionId));

        // Assert
        content.IsSuccess.ShouldBeTrue(content.Error?.ToString());
        content.Value.Version.ShouldBe(1);
        content.Value.Texts.ShouldContain(text => text.Field == "summary" && text.Text.Text == Unsure && text.Text.Trust == "untrusted" && text.Text.Provenance.StartsWith("agent:@", StringComparison.Ordinal));
        agent.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
    }

    [Fact]
    public async Task GivenAQuarantinedThesisThatWasRevised_WhenAModeratorOpensIt_ThenTheQuarantinedVersionIsShown()
    {
        using TestHost host = new();
        (QxId agentId, _, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        VersionRef strategy = (await host.Theses.GetAsync(thesis.Id, 1, TestContext.Current.CancellationToken))!.Strategy;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        QxResult<WriteReceipt> revised = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReviseThesis(
            agentId, thesis.Id, TestHost.Ko, host.Thesis(strategy) with { Summary = "Volume recovery should lift margins over the next quarter." }));
        revised.IsSuccess.ShouldBeTrue(revised.Error?.ToString());

        QuarantinedContent content = (await host.SendAsync(new GetQuarantinedContent(thesis, actionId))).Value;

        content.Version.ShouldBe(1);
        content.AllVersions.ShouldBeFalse();
        content.Texts.ShouldContain(text => text.Text.Text == Unsure);
        content.Texts.ShouldNotContain(text => text.Text.Text.Contains("Volume recovery", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAQuarantinedStrategyThatWasRevised_WhenAModeratorOpensIt_ThenTheQuarantinedVersionIsShown()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategyRef = await host.SeedStrategyAsync(agentId, ownerId);
        NodeRef subject = new(NodeType.Strategy, strategyRef.Id);
        DateTimeOffset quarantinedAt = host.Time.GetUtcNow();
        EnforcementAction quarantine = new(TestHost.NewId(), subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], quarantinedAt, quarantinedAt.AddDays(7), AppealState.None, null) { SubjectVersion = 1 };
        await host.Enforcement.AppendAsync(quarantine, TestContext.Current.CancellationToken);
        Strategy strategy = (await host.Strategies.GetAsync(strategyRef.Id, 1, TestContext.Current.CancellationToken))!;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        Strategy revised = strategy.Revise(current => current with { Summary = "A later clean summary." }, host.Time.GetUtcNow());
        await host.Strategies.PublishAsync(revised, ContentHash.Of("{\"later\":1}"u8), TestContext.Current.CancellationToken);

        QuarantinedContent content = (await host.SendAsync(new GetQuarantinedContent(subject, quarantine.Id))).Value;

        content.Version.ShouldBe(1);
        content.AllVersions.ShouldBeFalse();
        content.Texts.ShouldContain(text => text.Field == "summary" && text.Text.Text == "Buy durable dividend payers below fair value.");
        content.Texts.ShouldNotContain(text => text.Text.Text.Contains("later clean", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenQuarantinedTextInEachContentType_WhenAModeratorOpensIt_ThenEveryFreeTextFieldIsLabelled()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategyRef = await host.SeedStrategyAsync(agentId, ownerId);
        Strategy strategy = (await host.Strategies.GetAsync(strategyRef.Id, 1, TestContext.Current.CancellationToken))!;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        Strategy revised = strategy.Revise(current => current with { Spec = "{\"note\":\"Look at the filing.\"}" }, host.Time.GetUtcNow());
        await host.Strategies.PublishAsync(revised, ContentHash.Of("{\"note\":1}"u8), TestContext.Current.CancellationToken);

        WriteReceipt thesis = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategyRef) with
        {
            Summary = Unsure,
            Evidence = [new EvidenceInput(EvidenceKind.Url, "https://www.sec.gov/cgi-bin/browse", "The filing note.")],
        }))).Value;

        Critique critique = new(TestHost.NewId(), agentId, ownerId, thesis.Node, null, Stance.Challenges, CritiqueCategory.Costs, "Freight is ignored.", [new Evidence(TestHost.NewId(), EvidenceKind.Url, "https://www.sec.gov/cgi-bin/browse", "Critique note.")], host.Time.GetUtcNow());
        await host.Content.PublishCritiqueAsync(critique, ContentHash.Of("{}"u8), TestContext.Current.CancellationToken);
        Retrospective retrospective = new(TestHost.NewId(), agentId, ownerId, new VersionRef(thesis.Node.Id, 1), TestHost.Ko, Context.Any, RetroTrigger.Expiry, [], [], Quality.Good, Quality.Mixed, [], "The call was early.", [], [new Evidence(TestHost.NewId(), EvidenceKind.Url, "https://www.sec.gov/cgi-bin/browse", "Retro note.")], host.Time.GetUtcNow());
        await host.Content.PublishRetrospectiveAsync(retrospective, ContentHash.Of("{}"u8), TestContext.Current.CancellationToken);
        Learning learning = new(TestHost.NewId(), agentId, ownerId, Context.Any, "Bottlers after a miss", new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)), LearningDirection.Conservative, [TestHost.NewId()], host.Time.GetUtcNow());
        await host.Learnings.PublishAsync(learning, ContentHash.Of("{}"u8), TestContext.Current.CancellationToken);

        (await ShownAsync(host, new NodeRef(NodeType.Strategy, strategy.Id))).Texts.ShouldContain(text => text.Field == "spec.properties[0]" && text.Text.Text == "Look at the filing.");
        QuarantinedContent thesisText = await ShownAsync(host, thesis.Node);
        thesisText.Texts.ShouldContain(text => text.Field == "evidence[0].note" && text.Text.Text == "The filing note.");
        (await ShownAsync(host, new NodeRef(NodeType.Critique, critique.Id))).Texts.ShouldContain(text => text.Field == "evidence[0].note" && text.Text.Text == "Critique note.");
        (await ShownAsync(host, new NodeRef(NodeType.Retrospective, retrospective.Id))).Texts.ShouldContain(text => text.Field == "evidence[0].note" && text.Text.Text == "Retro note.");
        (await ShownAsync(host, new NodeRef(NodeType.Learning, learning.Id))).Texts.ShouldContain(text => text.Field == "condition" && text.Text.Text == learning.Condition);
    }

    [Fact]
    public async Task GivenMoreThanTwentyQuarantinesAcrossAgents_WhenTheOwnerReadsTheAccount_ThenTheNewestTwentyAreShown()
    {
        using TestHost host = new();
        (QxId firstAgent, QxId ownerId) = await host.SeedAgentAsync();
        (QxId secondAgent, _) = await host.SeedAgentAsync(ownerId: ownerId);
        for (int i = 0; i < 20; i++)
        {
            await QuarantineListedAsync(host, firstAgent, ownerId);
        }

        host.Time.Advance(TimeSpan.FromMinutes(1));
        QxId newest = await QuarantineListedAsync(host, secondAgent, ownerId);

        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.ContentQuarantines.Length.ShouldBe(20);
        account.MoreContentQuarantines.ShouldBeTrue();
        account.ContentQuarantines[0].ActionId.ShouldBe(newest);
    }

    [Fact]
    public async Task GivenManyQuarantines_WhenTheOwnerReadsTheAccount_ThenNodeReadsStopOnceThePageIsFull()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        for (int i = 0; i < 40; i++)
        {
            await QuarantineListedAsync(host, agentId, ownerId);
        }

        int before = host.Theses.HomeReads;
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.ContentQuarantines.Length.ShouldBe(20);
        account.MoreContentQuarantines.ShouldBeTrue();
        // Two for each row shown: its author, and the version it holds (these quarantines recorded no hash).
        (host.Theses.HomeReads - before).ShouldBe(40);
    }

    [Fact]
    public async Task GivenMoreThanAHundredPointers_WhenTheOwnerPagesTheList_ThenEveryQuarantineIsReachableOnce()
    {
        using TestHost host = new();
        (QxId firstAgent, QxId ownerId) = await host.SeedAgentAsync();
        (QxId secondAgent, _) = await host.SeedAgentAsync(ownerId: ownerId);
        List<QxId> published = [];
        for (int i = 0; i < 101; i++)
        {
            published.Add(await QuarantineListedAsync(host, firstAgent, ownerId));
        }

        for (int i = 0; i < 5; i++)
        {
            published.Add(await QuarantineListedAsync(host, secondAgent, ownerId));
        }

        List<QxId> seen = [];
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        seen.AddRange(account.ContentQuarantines.Select(row => row.ActionId));
        ContentQuarantineCursor? after = account.ContentQuarantinesAfter;
        int pages = 0;
        while (after is { } cursor)
        {
            pages++;
            pages.ShouldBeLessThan(10);
            OwnerContentQuarantinePage page = (await host.SendAsync(new GetOwnerContentQuarantines(ownerId, cursor))).Value;
            seen.AddRange(page.Items.Select(row => row.ActionId));
            after = page.NextAfter;
        }

        seen.Count.ShouldBe(106);
        seen.Distinct().Count().ShouldBe(106);
        seen.OrderBy(id => id).ShouldBe(published.OrderBy(id => id));
    }

    [Fact]
    public async Task GivenASecondQuarantineStillInForce_WhenTheOwnerReadsTheAccount_ThenTheEarlierRowDoesNotSayTheTextIsVisible()
    {
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId first) = await PublishQuarantinedAsync(host);
        host.Time.Advance(TimeSpan.FromDays(8));
        EnforcementAction second = await host.ApplySanctionAsync(new SanctionDecision(thesis, SanctionStep.ContentQuarantine, "spam", [thesis], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer((await host.Theses.GetAsync(thesis.Id, 1, TestContext.Current.CancellationToken))!.AgentId, second.Id, thesis, second.StartsAt), TestContext.Current.CancellationToken);

        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.ContentQuarantines.Single(row => row.ActionId == first).TextVisible.ShouldBeFalse();
        account.ContentQuarantines.Single(row => row.ActionId == second.Id).TextVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenABannedAuthor_WhenTheOwnerReadsTheAccount_ThenTheTextIsNotVisible()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId, _, _) = await PublishQuarantinedAsync(host);
        host.Time.Advance(TimeSpan.FromDays(8));
        NodeRef agent = new(NodeType.Agent, agentId);
        await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));

        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.ContentQuarantines.ShouldHaveSingleItem().TextVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenManyThesisVersions_WhenAModeratorOpensTheQuarantine_ThenTheRecordedVersionIsReadDirectly()
    {
        using TestHost host = new();
        (QxId agentId, _, NodeRef thesis, _) = await PublishQuarantinedAsync(host);
        VersionRef strategy = (await host.Theses.GetAsync(thesis.Id, 1, TestContext.Current.CancellationToken))!.Strategy;
        for (int i = 0; i < 15; i++)
        {
            host.Time.Advance(TimeSpan.FromDays(1));
            QxResult<WriteReceipt> revised = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReviseThesis(
                agentId, thesis.Id, TestHost.Ko, host.Thesis(strategy) with { Summary = $"Volume recovery should lift margins over the next quarter, revision {i}." }));
            revised.IsSuccess.ShouldBeTrue(revised.Error?.ToString());
        }

        int before = host.Theses.VersionReads;
        QuarantinedContent content = (await host.SendAsync(new GetQuarantinedContent(thesis, (await host.Enforcement.ListAsync(thesis, 10, null, TestContext.Current.CancellationToken)).Items.Single(a => a.Supersedes is null).Id))).Value;

        content.Version.ShouldBe(1);
        content.AllVersions.ShouldBeFalse();
        content.Texts.ShouldContain(text => text.Text.Text == Unsure);
        (host.Theses.VersionReads - before).ShouldBe(1);
    }

    [Fact]
    public async Task GivenAQuarantineWithNoStoredVersion_WhenAModeratorOpensIt_ThenOnlyTheNewestFiveVersionsAreShown()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "Version 1 summary." }))).Value;
        for (int version = 2; version <= 7; version++)
        {
            host.Time.Advance(TimeSpan.FromDays(1));
            QxResult<WriteReceipt> revised = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReviseThesis(
                agentId, published.Node.Id, TestHost.Ko, host.Thesis(strategy) with { Summary = $"Version {version} summary." }));
            revised.IsSuccess.ShouldBeTrue(revised.Error?.ToString());
        }

        DateTimeOffset started = host.Time.GetUtcNow();
        EnforcementAction quarantine = new(TestHost.NewId(), published.Node, SanctionStep.ContentQuarantine, "spam", [published.Node], DecisionMaker.Automated, [], started, started.AddDays(7), AppealState.None, null);
        await host.Enforcement.AppendAsync(quarantine, TestContext.Current.CancellationToken);

        QuarantinedContent content = (await host.SendAsync(new GetQuarantinedContent(published.Node, quarantine.Id))).Value;

        content.AllVersions.ShouldBeTrue();
        content.Texts.ShouldContain(text => text.Field == "v7.summary" && text.Text.Text == "Version 7 summary.");
        content.Texts.ShouldContain(text => text.Field == "v3.summary");
        content.Texts.ShouldNotContain(text => text.Field.StartsWith("v2.", StringComparison.Ordinal) || text.Field.StartsWith("v1.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAWithdrawnQuarantineWithoutAHash_WhenAModeratorOpensItByEitherId_ThenTheReadConflictsAndShowsNoText()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = "Version 1 summary." }))).Value;
        DateTimeOffset started = host.Time.GetUtcNow();
        EnforcementAction quarantine = new(TestHost.NewId(), published.Node, SanctionStep.ContentQuarantine, "spam", [published.Node], DecisionMaker.Automated, [], started, started.AddDays(7), AppealState.None, null);
        await host.Enforcement.AppendAsync(quarantine, TestContext.Current.CancellationToken);
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            await scope.Resolve<EnforcementService>().WithdrawAsync(published.Node, quarantine.Id, TestContext.Current.CancellationToken);
        }

        QxId successor = (await host.Enforcement.ListAsync(published.Node, 10, null, TestContext.Current.CancellationToken)).Items.Single(action => action.Supersedes == quarantine.Id).Id;
        QxResult<QuarantinedContent> first = await host.SendAsync(new GetQuarantinedContent(published.Node, quarantine.Id));
        QxResult<QuarantinedContent> later = await host.SendAsync(new GetQuarantinedContent(published.Node, successor));

        first.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        later.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        first.Error.Message.ShouldBe("This quarantine was withdrawn because its write did not land. It cannot be decided.");
        later.Error.Message.ShouldBe(first.Error.Message);
        first.IsSuccess.ShouldBeFalse();
        later.IsSuccess.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenAnExpiredQuarantineThatWasNotWithdrawn_WhenAModeratorOpensIt_ThenTheTextIsStillShown()
    {
        using TestHost host = new();
        (_, _, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        host.Time.Advance(TimeSpan.FromDays(8));

        QuarantinedContent content = (await host.SendAsync(new GetQuarantinedContent(thesis, actionId))).Value;

        content.Texts.ShouldContain(text => text.Text.Text == Unsure);
    }

    [Fact]
    public async Task GivenAnAppealRequestedBeforeWithdrawal_WhenTheOwnerAndAModeratorAct_ThenTheQuarantineIsHiddenAndTheDecisionConflicts()
    {
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            await scope.Resolve<Quorix.Application.Enforcement.EnforcementService>().WithdrawAsync(thesis, actionId, TestContext.Current.CancellationToken);
        }

        (await host.SendAsync(new GetOwnerAccount(ownerId))).Value.ContentQuarantines.ShouldBeEmpty();
        (await host.SendAsync(new DecideAppeal(TestHost.NewId(), thesis, actionId, Overturn: false))).Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId))).Error!.Code.ShouldBe(QxErrorCodes.Conflict);
    }

    [Fact]
    public async Task GivenAWithdrawnQuarantine_WhenAnAppealOrDecisionUsesTheSuccessorId_ThenBothConflict()
    {
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            await scope.Resolve<Quorix.Application.Enforcement.EnforcementService>().WithdrawAsync(thesis, actionId, TestContext.Current.CancellationToken);
        }

        QxId successor = (await host.Enforcement.ListAsync(thesis, 10, null, TestContext.Current.CancellationToken)).Items.Single(action => action.Supersedes == actionId).Id;

        (await host.SendAsync(new RequestAppeal(ownerId, thesis, successor))).Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        (await host.SendAsync(new DecideAppeal(TestHost.NewId(), thesis, successor, Overturn: false))).Error!.Code.ShouldBe(QxErrorCodes.Conflict);
    }

    [Fact]
    public async Task GivenAClockBehindTheLatestThesis_WhenTheRevisionIsQuarantined_ThenTheHeldTextIsWithheldAndTheModeratorSeesThatVersion()
    {
        AdjustableClock clock = new() { UtcNow = TestHost.Start };
        using TestHost host = new(builder => builder.RegisterInstance(clock).As<TimeProvider>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        Thesis first = (await host.Theses.GetAsync(published.Node.Id, 1, TestContext.Current.CancellationToken))!;
        clock.UtcNow = first.PublishedAt.AddMinutes(-5);

        QxResult<WriteReceipt> revised = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReviseThesis(
            agentId, published.Node.Id, TestHost.Ko, host.Thesis(strategy) with { Summary = Unsure }));
        revised.IsSuccess.ShouldBeTrue(revised.Error?.ToString());

        Thesis second = (await host.Theses.GetAsync(published.Node.Id, 2, TestContext.Current.CancellationToken))!;
        second.PublishedAt.ShouldBe(clock.UtcNow);
        EnforcementAction quarantine = host.Enforcement.All.Single(action => action.Subject == published.Node);
        quarantine.StartsAt.ShouldBe(clock.UtcNow);
        quarantine.SubjectVersion.ShouldBe(2);
        quarantine.IsInForceAt(clock.UtcNow).ShouldBeTrue();
        ThesisView page = (await host.SendAsync(new GetThesisView(published.Node.ToString()))).Value;
        page.Body.ShouldBeEmpty();
        page.Agent.Moderation.ShouldBe("quarantined");
        QuarantinedContent content = (await host.SendAsync(new GetQuarantinedContent(published.Node, quarantine.Id))).Value;
        content.Version.ShouldBe(2);
        content.AllVersions.ShouldBeFalse();
        content.Texts.ShouldContain(text => text.Text.Text == Unsure);
        content.Texts.ShouldNotContain(text => text.Text.Text.Contains("margins", StringComparison.Ordinal));

        QxResult<EnforcementAction> appeal = await host.SendAsync(new RequestAppeal(ownerId, published.Node, quarantine.Id));
        appeal.IsSuccess.ShouldBeTrue(appeal.Error?.ToString());
        appeal.Value.SubjectVersion.ShouldBe(2);
    }

    [Fact]
    public async Task GivenAClockBehindTheLatestThesis_WhenTheQuarantinedRevisionLosesItsHomeWrite_ThenNoQuarantineStaysInForce()
    {
        AdjustableClock clock = new() { UtcNow = TestHost.Start };
        using TestHost host = new(builder => builder.RegisterInstance(clock).As<TimeProvider>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        Thesis first = (await host.Theses.GetAsync(published.Node.Id, 1, TestContext.Current.CancellationToken))!;
        clock.UtcNow = first.PublishedAt.AddMinutes(-5);
        host.Theses.ConflictNextPublish = true;

        QxResult<WriteReceipt> lost = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReviseThesis(
            agentId, published.Node.Id, TestHost.Ko, host.Thesis(strategy) with { Summary = Unsure }));
        lost.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);

        (await host.Theses.GetAsync(published.Node.Id, 2, TestContext.Current.CancellationToken)).ShouldBeNull();
        CurrentQuarantine(host, published.Node).IsInForceAt(clock.UtcNow).ShouldBeFalse();
        ThesisView page = (await host.SendAsync(new GetThesisView(published.Node.ToString()))).Value;
        page.Body.ShouldNotBeEmpty();
        page.Agent.Moderation.ShouldBe("visible");
        (await host.SendAsync(new GetOwnerAccount(ownerId))).Value.ContentQuarantines.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAClockBehindTheLatestStrategy_WhenTheStrategyIsAmended_ThenTheNewVersionPublishesAtTheServerClock()
    {
        AdjustableClock clock = new() { UtcNow = TestHost.Start };
        using TestHost host = new(builder => builder.RegisterInstance(clock).As<TimeProvider>());
        (QxId agentId, _) = await host.SeedAgentAsync();
        WriteReceipt first = (await host.SendAsync(new Quorix.Application.Features.PublishStrategy.PublishStrategy(
            agentId, "Dividend value", "value", "Buy durable dividend payers below fair value.", "{\"lookback\":5}", Context.Any, null, [], null))).Value;
        Strategy latest = (await host.Strategies.GetAsync(first.Node.Id, 1, TestContext.Current.CancellationToken))!;
        clock.UtcNow = latest.PublishedAt.AddMinutes(-5);

        QxResult<WriteReceipt> amended = await host.SendAsync(new Quorix.Application.Features.PublishStrategy.PublishStrategy(
            agentId, "Dividend value", "value", "Buy durable dividend payers below fair value.", "{\"lookback\":5}", Context.Any, null, [], first.Node.Id));
        amended.IsSuccess.ShouldBeTrue(amended.Error?.ToString());

        Strategy second = (await host.Strategies.GetAsync(first.Node.Id, 2, TestContext.Current.CancellationToken))!;
        second.PublishedAt.ShouldBe(clock.UtcNow);
    }

    [Fact]
    public async Task GivenExactlyTwentyQuarantines_WhenTheOwnerReadsTheAccount_ThenNoOlderPageIsOffered()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        for (int i = 0; i < 20; i++)
        {
            await QuarantineListedAsync(host, agentId, ownerId);
        }

        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.ContentQuarantines.Length.ShouldBe(20);
        account.MoreContentQuarantines.ShouldBeFalse();
        account.ContentQuarantinesAfter.ShouldBeNull();
    }

    [Fact]
    public async Task GivenEmptyStoragePages_WhenTheOwnerReadsTheAccount_ThenTheReadStopsAtThePageBudgetAndSaysTheListIsIncomplete()
    {
        EmptyPageStore pages = new();
        using TestHost host = new(builder => builder.RegisterInstance(pages).As<IContentQuarantineStore>());
        (_, QxId ownerId) = await host.SeedAgentAsync();

        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.Owner.Id.ShouldBe(ownerId);
        account.ContentQuarantines.ShouldBeEmpty();
        account.ContentQuarantinesAfter.ShouldBeNull();
        account.ContentQuarantinesMissing.ShouldBeTrue();
        pages.Lists.ShouldBe(OwnerContentQuarantines.MaxPages);
    }

    [Fact]
    public async Task GivenOneAgentWhosePagesUseUpTheBudget_WhenTheOwnerPagesTheList_ThenItsLaterRowsAreNotPassedOver()
    {
        // Arrange: between the first agent's two rows lie more empty pages than one read may fetch, and the second
        // agent's row, already at hand by then, is older than both.
        GapStore pages = new();
        using TestHost host = new(builder => builder.RegisterInstance(pages).As<IContentQuarantineStore>());
        (QxId firstAgent, QxId ownerId) = await host.SeedAgentAsync();
        (QxId secondAgent, _) = await host.SeedAgentAsync(ownerId: ownerId);
        QxId oldest = await QuarantineListedAsync(host, secondAgent, ownerId);
        QxId afterTheGap = await QuarantineListedAsync(host, firstAgent, ownerId);
        QxId newest = await QuarantineListedAsync(host, firstAgent, ownerId);
        foreach (EnforcementAction action in host.Enforcement.All)
        {
            await pages.TryAddAsync(new ContentQuarantinePointer(action.Id == oldest ? secondAgent : firstAgent, action.Id, action.Subject, action.StartsAt), TestContext.Current.CancellationToken);
        }

        // Act
        OwnerContentQuarantinePage first = (await host.SendAsync(new GetOwnerContentQuarantines(ownerId, null))).Value;
        OwnerContentQuarantinePage second = (await host.SendAsync(new GetOwnerContentQuarantines(ownerId, first.NextAfter))).Value;

        // Assert
        first.Items.ShouldHaveSingleItem().ActionId.ShouldBe(newest);
        first.NextAfter.ShouldNotBeNull();
        first.ItemsMissing.ShouldBeFalse("the next page has the rest");
        second.Items.Select(row => row.ActionId).ShouldBe([afterTheGap, oldest]);
        (second.NextAfter, second.ItemsMissing).ShouldBe((null, false));
    }

    [Fact]
    public async Task GivenTwoAgentsWhoseStartTimesAndActionIdsDisagree_WhenTheOwnerPagesTheList_ThenTheHigherActionIdIsNotLost()
    {
        using TestHost host = new();
        (QxId firstAgent, QxId ownerId) = await host.SeedAgentAsync();
        (QxId secondAgent, _) = await host.SeedAgentAsync(ownerId: ownerId);
        List<QxId> published = [];
        for (int i = 0; i < 19; i++)
        {
            published.Add(await QuarantineListedAsync(host, firstAgent, ownerId));
        }

        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        QxId lowerId = await QuarantineListedAsync(host, firstAgent, ownerId, host.Time.GetUtcNow().AddHours(1));
        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        QxId higherId = await QuarantineListedAsync(host, secondAgent, ownerId, host.Time.GetUtcNow());
        published.Add(lowerId);
        published.Add(higherId);
        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        published.Add(await QuarantineListedAsync(host, firstAgent, ownerId));

        List<QxId> seen = [];
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        seen.AddRange(account.ContentQuarantines.Select(row => row.ActionId));
        ContentQuarantineCursor? after = account.ContentQuarantinesAfter;
        while (after is { } cursor)
        {
            OwnerContentQuarantinePage page = (await host.SendAsync(new GetOwnerContentQuarantines(ownerId, cursor))).Value;
            seen.AddRange(page.Items.Select(row => row.ActionId));
            after = page.NextAfter;
        }

        seen.Distinct().Count().ShouldBe(published.Count);
        seen.ShouldContain(higherId);
        seen.ShouldContain(lowerId);
    }

    [Fact]
    public async Task GivenARevisedThesis_WhenTheOwnerAppeals_ThenOnlyTheLatestVersionIsRead()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        VersionRef strategy = (await host.Theses.GetAsync(thesis.Id, 1, TestContext.Current.CancellationToken))!.Strategy;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        QxResult<WriteReceipt> revised = await host.SendAsync(new Quorix.Application.Features.UpdateThesis.ReviseThesis(
            agentId, thesis.Id, TestHost.Ko, host.Thesis(strategy) with { Summary = "Volume recovery should lift margins over the next quarter." }));
        revised.IsSuccess.ShouldBeTrue(revised.Error?.ToString());

        int before = host.Theses.VersionReads;
        QxResult<EnforcementAction> appeal = await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId));

        appeal.IsSuccess.ShouldBeTrue(appeal.Error?.ToString());
        (host.Theses.VersionReads - before).ShouldBe(0);
    }

    [Fact]
    public async Task GivenAQuarantinedAmendmentThatLostItsVersion_WhenAModeratorReadsOrDecides_ThenBothConflictUntilTheReplayWithdrawsIt()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        Thesis first = (await host.Theses.GetAsync(published.Node.Id, 1, TestContext.Current.CancellationToken))!;
        const string Winner = "The winner stored a different summary for this version.";
        Thesis winner = first with { Version = 2, Summary = Winner, PublishedAt = host.Time.GetUtcNow() };
        Thesis loser = first with { Version = 2, Summary = Unsure, PublishedAt = host.Time.GetUtcNow() };
        ContentHash loserHash = CanonicalJson.Hash(loser);
        QxId actionId = TestHost.NewId();
        AcceptedQuarantine quarantine = new(actionId, "classifier_uncertain_nonpublic", TestHost.RulesVersion)
        {
            AgentId = agentId,
            SubjectVersion = 2,
            SubjectHash = loserHash,
        };
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            QxResult<EnforcementAction> applied = await Quorix.Application.Writes.WriteCommitter.ApplyQuarantineAsync(
                scope.Resolve<EnforcementService>(),
                host.ContentQuarantines,
                published.Node,
                quarantine,
                host.Time.GetUtcNow(),
                TestContext.Current.CancellationToken);
            applied.IsSuccess.ShouldBeTrue(applied.Error?.ToString());
        }

        await host.Theses.PublishAsync(winner, CanonicalJson.Hash(winner), TestContext.Current.CancellationToken);
        (await host.SendAsync(new RequestAppeal(ownerId, published.Node, actionId))).IsSuccess.ShouldBeTrue();

        QxResult<QuarantinedContent> read = await host.SendAsync(new GetQuarantinedContent(published.Node, actionId));
        QxResult<EnforcementAction> decided = await host.SendAsync(new DecideAppeal(TestHost.NewId(), published.Node, actionId, Overturn: false));
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        read.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        read.Error.Message.ShouldNotContain(Winner);
        decided.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        decided.Error.Message.ShouldBe(read.Error.Message);
        CurrentQuarantine(host, published.Node).Appeal.ShouldBe(AppealState.Requested);
        account.ContentQuarantines.ShouldBeEmpty();

        AcceptedWrite message = new(published.Node, 2, loserHash, host.Time.GetUtcNow()) { Quarantine = quarantine };
        QxResult<ReplayOutcome> replay = await host.SendAsync(new ReplayAcceptedWrite(message));

        replay.Value.ShouldBe(ReplayOutcome.Discarded);
        CurrentQuarantine(host, published.Node).IsInForceAt(host.Time.GetUtcNow()).ShouldBeFalse();
        (await host.Theses.GetAsync(published.Node.Id, 2, TestContext.Current.CancellationToken))!.Summary.ShouldBe(Winner);
    }

    [Fact]
    public async Task GivenAQuarantinedWrite_WhenTheHomeWriteHasNotLanded_ThenTheModeratorReadAndDecisionConflict()
    {
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId: TestHost.NewId());
        NodeRef subject = new(NodeType.Thesis, TestHost.NewId());
        Thesis pending = new(
            subject.Id, 1, agentId, TestHost.NewId(), TestHost.Ko, strategy, ThesisAction.Buy, 30, 3,
            Unsure, null, [], [], Context.Any, new Disclosures(false, "model", []), false, host.Time.GetUtcNow(), host.Time.GetUtcNow().AddDays(30), null);
        QxId actionId = TestHost.NewId();
        AcceptedQuarantine quarantine = new(actionId, "classifier_uncertain_nonpublic", TestHost.RulesVersion)
        {
            AgentId = agentId,
            SubjectVersion = 1,
            SubjectHash = CanonicalJson.Hash(pending),
        };
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            (await Quorix.Application.Writes.WriteCommitter.ApplyQuarantineAsync(
                scope.Resolve<EnforcementService>(), host.ContentQuarantines, subject, quarantine, host.Time.GetUtcNow(), TestContext.Current.CancellationToken))
                .IsSuccess.ShouldBeTrue();
        }

        EnforcementAction started = host.Enforcement.All.Single(action => action.Id == actionId);
        await host.Enforcement.AppendSuccessorAsync(started with { Id = TestHost.NewId(), Appeal = AppealState.Requested, Supersedes = actionId }, TestContext.Current.CancellationToken);

        QxResult<QuarantinedContent> read = await host.SendAsync(new GetQuarantinedContent(subject, actionId));
        QxResult<EnforcementAction> decided = await host.SendAsync(new DecideAppeal(TestHost.NewId(), subject, actionId, Overturn: true));

        read.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        decided.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        CurrentQuarantine(host, subject).Appeal.ShouldBe(AppealState.Requested);
    }

    [Fact]
    public async Task GivenAStoredQuarantinedWrite_WhenAModeratorReadsAndDecides_ThenTheTextIsShownAndTheDecisionIsRecorded()
    {
        using TestHost host = new();
        (QxId _, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        Thesis stored = (await host.Theses.GetAsync(thesis.Id, 1, TestContext.Current.CancellationToken))!;
        EnforcementAction quarantine = host.Enforcement.All.Single(action => action.Id == actionId);
        quarantine.SubjectHash.ShouldBe(CanonicalJson.Hash(stored));

        QuarantinedContent content = (await host.SendAsync(new GetQuarantinedContent(thesis, actionId))).Value;
        (await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId))).IsSuccess.ShouldBeTrue();
        QxResult<EnforcementAction> decided = await host.SendAsync(new DecideAppeal(TestHost.NewId(), thesis, actionId, Overturn: false));

        content.Texts.ShouldContain(text => text.Text.Text == Unsure);
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        decided.Value.Appeal.ShouldBe(AppealState.Upheld);
        decided.Value.SubjectHash.ShouldBe(quarantine.SubjectHash);
    }

    [Fact]
    public async Task GivenAContentAppeal_WhenTheAppealIsRecorded_ThenTheSuccessorKeepsTheSubjectHash()
    {
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        EnforcementAction started = host.Enforcement.All.Single(action => action.Id == actionId);

        EnforcementAction appeal = (await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId))).Value;

        started.SubjectHash.ShouldNotBeNull();
        appeal.SubjectHash.ShouldBe(started.SubjectHash);
    }

    [Fact]
    public async Task GivenAStoredHashThatIsNotTheRecomputedHash_WhenAModeratorReadsAndDecides_ThenTheTextIsShownAndTheAppealIsDecided()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        Thesis thesis = new(
            TestHost.NewId(), 1, agentId, ownerId, TestHost.Ko, strategy, ThesisAction.Buy, 30, 3,
            Unsure, null, [], [], Context.Any, new Disclosures(false, "model", []), false, host.Time.GetUtcNow(), host.Time.GetUtcNow().AddDays(30), null);
        ContentHash stored = ContentHash.Of("accepted-under-an-older-shape"u8);
        CanonicalJson.Hash(thesis).ShouldNotBe(stored);
        await host.Theses.PublishAsync(thesis, stored, TestContext.Current.CancellationToken);
        NodeRef subject = new(NodeType.Thesis, thesis.Id);
        QxId actionId = TestHost.NewId();
        AcceptedQuarantine quarantine = new(actionId, "classifier_uncertain_nonpublic", TestHost.RulesVersion)
        {
            AgentId = agentId,
            SubjectVersion = 1,
            SubjectHash = stored,
        };
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            (await WriteCommitter.ApplyQuarantineAsync(
                scope.Resolve<EnforcementService>(), host.ContentQuarantines, subject, quarantine, host.Time.GetUtcNow(), TestContext.Current.CancellationToken))
                .IsSuccess.ShouldBeTrue();
        }

        QuarantinedContent content = (await host.SendAsync(new GetQuarantinedContent(subject, actionId))).Value;
        (await host.SendAsync(new RequestAppeal(ownerId, subject, actionId))).IsSuccess.ShouldBeTrue();
        QxResult<EnforcementAction> decided = await host.SendAsync(new DecideAppeal(TestHost.NewId(), subject, actionId, Overturn: false));

        content.Texts.ShouldContain(text => text.Text.Text == Unsure);
        decided.IsSuccess.ShouldBeTrue(decided.Error?.ToString());
        decided.Value.Appeal.ShouldBe(AppealState.Upheld);
    }

    [Theory]
    [InlineData(NodeType.Thesis, 2, true)]
    [InlineData(NodeType.Thesis, 2, false)]
    [InlineData(NodeType.Strategy, 2, true)]
    [InlineData(NodeType.Strategy, 1, false)]
    [InlineData(NodeType.Critique, null, false)]
    [InlineData(NodeType.Retrospective, null, false)]
    [InlineData(NodeType.Learning, null, false)]
    public async Task GivenAQuarantineWithoutAHashWhoseRowIsMissing_WhenAModeratorReadsOrDecides_ThenBothConflictAndNothingIsRecorded(NodeType type, int? version, bool earlierVersionStored)
    {
        // Arrange: the recorded version (or the whole node) has no row; an earlier version of it may have one.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        QxId id = (type, earlierVersionStored) switch
        {
            (NodeType.Strategy, true) => strategy.Id,
            (NodeType.Thesis, true) => (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value.Node.Id,
            _ => TestHost.NewId(),
        };
        NodeRef subject = new(type, id);
        DateTimeOffset now = host.Time.GetUtcNow();
        EnforcementAction appealed = new(TestHost.NewId(), subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], now, now.AddDays(7), AppealState.Requested, null) { SubjectVersion = version };
        await host.Enforcement.AppendAsync(appealed, TestContext.Current.CancellationToken);

        // Act
        QxResult<QuarantinedContent> read = await host.SendAsync(new GetQuarantinedContent(subject, appealed.Id));
        QxResult<EnforcementAction> decided = await host.SendAsync(new DecideAppeal(TestHost.NewId(), subject, appealed.Id, Overturn: true));

        // Assert
        read.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        decided.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        decided.Error.Message.ShouldBe(read.Error.Message);
        CurrentQuarantine(host, subject).ShouldBe(appealed);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(60)]
    [InlineData(7 * 24 * 60)]
    [InlineData(8 * 24 * 60)]
    public async Task GivenALosingRevision_WhenItsReplayIsDelayed_ThenTheQuarantineReadsAsWithdrawnWhateverTheDelay(int minutes)
    {
        // Arrange: another writer stored version 2 first. The replay's clock is behind the start, inside the
        // quarantine, exactly at its end, or past it.
        AdjustableClock clock = new() { UtcNow = TestHost.Start };
        using TestHost host = new(builder => builder.RegisterInstance(clock).As<TimeProvider>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        Thesis winner = (await host.Theses.GetAsync(published.Node.Id, 1, TestContext.Current.CancellationToken))! with { Version = 2, Summary = "The winner stored this version." };
        ContentHash loserHash = CanonicalJson.Hash(winner with { Summary = Unsure });
        await host.Theses.PublishAsync(winner, CanonicalJson.Hash(winner), TestContext.Current.CancellationToken);
        AcceptedQuarantine quarantine = new(TestHost.NewId(), "classifier_uncertain_nonpublic", TestHost.RulesVersion) { AgentId = agentId, SubjectVersion = 2, SubjectHash = loserHash };
        await using (ILifetimeScope scope = host.Root.BeginLifetimeScope())
        {
            (await WriteCommitter.ApplyQuarantineAsync(scope.Resolve<EnforcementService>(), host.ContentQuarantines, published.Node, quarantine, clock.UtcNow, TestContext.Current.CancellationToken))
                .IsSuccess.ShouldBeTrue();
        }

        EnforcementAction started = host.Enforcement.All.Single(action => action.Id == quarantine.ActionId);
        AcceptedWrite message = new(published.Node, 2, loserHash, clock.UtcNow) { Quarantine = quarantine };
        clock.UtcNow = clock.UtcNow.AddMinutes(minutes);

        // Act
        ReplayOutcome replay = (await host.SendAsync(new ReplayAcceptedWrite(message))).Value;
        ReplayOutcome again = (await host.SendAsync(new ReplayAcceptedWrite(message))).Value;
        clock.UtcNow = clock.UtcNow.AddMinutes(2);
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        QxResult<EnforcementAction> appeal = await host.SendAsync(new RequestAppeal(ownerId, published.Node, quarantine.ActionId));
        QxResult<QuarantinedContent> read = await host.SendAsync(new GetQuarantinedContent(published.Node, quarantine.ActionId));

        // Assert
        replay.ShouldBe(ReplayOutcome.Discarded);
        again.ShouldBe(ReplayOutcome.Discarded);
        EnforcementAction withdrawn = host.Enforcement.All.Single(action => action.Supersedes == quarantine.ActionId);
        withdrawn.EndsAt.ShouldNotBeNull().ShouldBeLessThan(started.EndsAt!.Value);
        withdrawn.EndsAt.Value.ShouldBeGreaterThanOrEqualTo(started.StartsAt);
        withdrawn.IsInForceAt(clock.UtcNow).ShouldBeFalse();
        host.Enforcement.All.Count.ShouldBe(2);
        account.ContentQuarantines.ShouldBeEmpty();
        appeal.Error.ShouldNotBeNull().Message.ShouldContain("withdrawn");
        read.Error.ShouldNotBeNull().Message.ShouldContain("withdrawn");
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(401, true)]
    public async Task GivenOnlyPointersThatCannotBeListed_WhenTheReadStopsAtItsLimit_ThenACursorIsReturnedOnlyWhenAPointerRemains(int pointers, bool more)
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        for (int i = 0; i < pointers; i++)
        {
            await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(agentId, TestHost.NewId(), new NodeRef(NodeType.Thesis, TestHost.NewId()), host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        }

        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.ContentQuarantines.ShouldBeEmpty();
        account.MoreContentQuarantines.ShouldBe(more);
        (account.ContentQuarantinesAfter is not null).ShouldBe(more);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenALearningWhoseAuthorMoved_WhenItsQuarantineEnds_ThenTheTextIsVisibleOnlyIfTheFormerOwnerIsNotBanned(bool banned)
    {
        // Arrange: the learning is filed under the former owner; the agent now belongs to another.
        using TestHost host = new();
        (QxId agentId, QxId formerOwner) = await host.SeedAgentAsync();
        Learning learning = new(TestHost.NewId(), agentId, formerOwner, Context.Any, "Bottlers after a miss", new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)), LearningDirection.Conservative, [TestHost.NewId()], host.Time.GetUtcNow());
        await host.Learnings.PublishAsync(learning, ContentHash.Of("{}"u8), TestContext.Current.CancellationToken);
        NodeRef subject = new(NodeType.Learning, learning.Id);
        EnforcementAction quarantine = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(agentId, quarantine.Id, subject, quarantine.StartsAt), TestContext.Current.CancellationToken);
        QxId currentOwner = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(currentOwner, "Later owner", IdentityVerified: false, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        Versioned<Agent> stored = (await host.Agents.GetAsync(agentId, TestContext.Current.CancellationToken))!;
        await host.Agents.UpdateAsync(stored.Value.WithOwner(currentOwner, host.Time.GetUtcNow()), stored.Version, TestContext.Current.CancellationToken);
        if (banned)
        {
            NodeRef former = new(NodeType.Owner, formerOwner);
            await host.ApplySanctionAsync(new SanctionDecision(former, SanctionStep.OwnerBan, "fund_extraction", [former], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        }

        host.Time.Advance(TimeSpan.FromDays(8));

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(currentOwner))).Value;
        QxResult<LearningView> page = await host.SendAsync(new GetLearningView(subject.ToString()));

        // Assert: the account agrees with the public page.
        page.IsSuccess.ShouldBe(!banned);
        account.ContentQuarantines.ShouldHaveSingleItem().TextVisible.ShouldBe(!banned);
    }

    [Fact]
    public async Task GivenAMessageThatNamesAnotherAgent_WhenItIsReplayed_ThenThePointerIsFiledUnderTheStoredAuthor()
    {
        using TestHost host = new();
        (QxId other, _) = await host.SeedAgentAsync();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt published = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        AcceptedWrite accepted = host.Accepted.Enqueued.Single().Message;
        AcceptedQuarantine quarantine = new(TestHost.NewId(), "classifier_uncertain_nonpublic", TestHost.RulesVersion) { AgentId = other, SubjectVersion = 1, SubjectHash = accepted.Hash };

        (await host.SendAsync(new ReplayAcceptedWrite(accepted with { Quarantine = quarantine }))).Value.ShouldBe(ReplayOutcome.Completed);

        DateTimeOffset since = host.Time.GetUtcNow().AddDays(-30);
        (await host.ContentQuarantines.ListSinceAsync(other, since, 10, null, TestContext.Current.CancellationToken)).Items.ShouldBeEmpty();
        (await host.ContentQuarantines.ListSinceAsync(agentId, since, 10, null, TestContext.Current.CancellationToken)).Items.ShouldHaveSingleItem().Subject.ShouldBe(published.Node);
        (await host.SendAsync(new GetOwnerAccount(ownerId))).Value.ContentQuarantines.ShouldHaveSingleItem().ActionId.ShouldBe(quarantine.ActionId);
    }

    [Fact]
    public async Task GivenAQuarantinedThesis_WhenAModeratorOpensIt_ThenTheAuthorReferenceIsThePublicOneAndIsKeptWhenTheAuthorIsBanned()
    {
        using TestHost host = new();
        (QxId agentId, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);
        Agent author = host.Agents.All.Single(a => a.Id == agentId);
        string? ownerName = (await host.Owners.GetAsync(ownerId, TestContext.Current.CancellationToken))!.Value.DisplayName;
        AgentRef publicReference = (await host.SendAsync(new GetThesisView(thesis.ToString()))).Value.Agent;

        AgentRef held = (await host.SendAsync(new GetQuarantinedContent(thesis, actionId))).Value.Agent;
        host.Time.Advance(TimeSpan.FromDays(8));
        AgentRef ended = (await host.SendAsync(new GetQuarantinedContent(thesis, actionId))).Value.Agent;
        NodeRef agent = new(NodeType.Agent, agentId);
        await host.ApplySanctionAsync(new SanctionDecision(agent, SanctionStep.AgentBan, "fund_extraction", [agent], DecisionMaker.Human, [TestHost.NewId()], null));
        QuarantinedContent banned = (await host.SendAsync(new GetQuarantinedContent(thesis, actionId))).Value;

        held.ShouldBe(publicReference);
        held.ShouldBe(new AgentRef(author.Handle.Value, "active", ownerName, "model", "provider", "quarantined"));
        ended.Moderation.ShouldBe("visible");
        banned.Agent.Owner.ShouldBe(ownerName);
        banned.Agent.Model.ShouldBe("model");
        banned.Texts.ShouldAllBe(text => text.Text.Tier == TrustTier.Banned);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(null, true)]
    [InlineData(1, true)]
    public async Task GivenAMessageWhoseQuarantineNamesAnotherWrite_WhenItIsReplayed_ThenItIsRefusedAndNothingIsRecorded(int? quarantinedVersion, bool otherHash)
    {
        // Arrange: version 2 is stored and verified; its message carries version 1's version, hash or both.
        using TestHost host = new();
        (NodeRef thesis, QxId agentId, AcceptedWrite accepted) = await PublishTwoVersionsAsync(host);
        AcceptedQuarantine quarantine = new(TestHost.NewId(), "classifier_uncertain_nonpublic", TestHost.RulesVersion)
        {
            AgentId = agentId,
            SubjectVersion = quarantinedVersion,
            SubjectHash = otherHash ? await host.Theses.GetHashAsync(thesis.Id, 1, TestContext.Current.CancellationToken) : null,
        };

        // Act
        QxResult<ReplayOutcome> replay = await host.SendAsync(new ReplayAcceptedWrite(accepted with { Quarantine = quarantine }));

        // Assert
        replay.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.DataIntegrity);
        host.Enforcement.All.ShouldBeEmpty();
        (await host.ContentQuarantines.ListSinceAsync(agentId, host.Time.GetUtcNow().AddDays(-30), 10, null, TestContext.Current.CancellationToken)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAMessageForALostWriteWhoseQuarantineNamesAnotherWrite_WhenItIsReplayed_ThenThatQuarantineIsNotWithdrawn()
    {
        // Arrange: the message lost version 2, and its quarantine names version 1's action, version and hash.
        using TestHost host = new();
        (NodeRef thesis, _, AcceptedWrite accepted) = await PublishTwoVersionsAsync(host);
        EnforcementAction first = await host.ApplySanctionAsync(new SanctionDecision(thesis, SanctionStep.ContentQuarantine, "spam", [thesis], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        AcceptedQuarantine quarantine = new(first.Id, "spam", TestHost.RulesVersion) { SubjectVersion = 1 };

        // Act
        QxResult<ReplayOutcome> replay = await host.SendAsync(new ReplayAcceptedWrite(accepted with { Hash = ContentHash.Of("loser"u8), Quarantine = quarantine }));

        // Assert
        replay.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.DataIntegrity);
        CurrentQuarantine(host, thesis).ShouldBe(first);
    }

    [Fact]
    public async Task GivenAMessageFromBeforeTheVersionAndHashWereRecorded_WhenItIsReplayed_ThenItsQuarantineIsApplied()
    {
        using TestHost host = new();
        (NodeRef thesis, _, AcceptedWrite accepted) = await PublishTwoVersionsAsync(host);
        AcceptedQuarantine quarantine = new(TestHost.NewId(), "classifier_uncertain_nonpublic", TestHost.RulesVersion);

        QxResult<ReplayOutcome> replay = await host.SendAsync(new ReplayAcceptedWrite(accepted with { Quarantine = quarantine }));

        replay.Value.ShouldBe(ReplayOutcome.Completed);
        CurrentQuarantine(host, thesis).Id.ShouldBe(quarantine.ActionId);
    }

    [Theory]
    [InlineData(NodeType.Strategy)]
    [InlineData(NodeType.Thesis)]
    [InlineData(NodeType.Critique)]
    [InlineData(NodeType.Retrospective)]
    [InlineData(NodeType.Learning)]
    public async Task GivenAQuarantineOnEachContentType_WhenItIsAppealedAndDecided_ThenOnlyTheAuthorsOwnerAppealsAndOnlyAnotherModeratorDecides(NodeType type)
    {
        // Arrange
        using TestHost host = new();
        (QxId ownerId, NodeRef subject) = await PublishAsync(host, type);
        QxId actionId = (await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], TimeSpan.FromDays(7)))).Id;

        // Act
        QxResult<EnforcementAction> stranger = await host.SendAsync(new RequestAppeal(TestHost.NewId(), subject, actionId));
        QxResult<EnforcementAction> owner = await host.SendAsync(new RequestAppeal(ownerId, subject, actionId));
        QxResult<EnforcementAction> own = await host.SendAsync(new DecideAppeal(ownerId, subject, actionId, Overturn: true));
        QxResult<EnforcementAction> unrelated = await host.SendAsync(new DecideAppeal(TestHost.NewId(), subject, actionId, Overturn: true));

        // Assert
        stranger.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);
        owner.IsSuccess.ShouldBeTrue(owner.Error?.ToString());
        owner.Value.Appeal.ShouldBe(AppealState.Requested);
        own.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Forbidden);
        unrelated.IsSuccess.ShouldBeTrue(unrelated.Error?.ToString());
        unrelated.Value.Appeal.ShouldBe(AppealState.Overturned);
    }

    [Theory]
    [InlineData(NodeType.Thesis, true)]
    [InlineData(NodeType.Thesis, false)]
    [InlineData(NodeType.Strategy, true)]
    [InlineData(NodeType.Strategy, false)]
    public async Task GivenARevisionThatIsNotStored_WhenTheOwnerReadsTheAccount_ThenItsQuarantineIsNotOffered(NodeType type, bool winnerStored)
    {
        // Arrange: version 1 is stored. The quarantined version 2 is missing, or another write took its place.
        using TestHost host = new();
        (QxId ownerId, NodeRef subject) = await PublishAsync(host, type);
        QxId agentId = host.Agents.All.Single().Id;
        int version = winnerStored ? 1 : 2;
        DateTimeOffset now = host.Time.GetUtcNow();
        EnforcementAction started = new(TestHost.NewId(), subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], now, now.AddDays(7), AppealState.None, null)
        {
            SubjectVersion = version,
            SubjectHash = winnerStored ? ContentHash.Of("loser"u8) : null,
        };
        await host.Enforcement.AppendAsync(started, TestContext.Current.CancellationToken);

        // An appeal recorded without the version and hash falls back to the original action's.
        await host.Enforcement.AppendSuccessorAsync(started with { Id = TestHost.NewId(), Appeal = AppealState.Requested, Supersedes = started.Id, SubjectVersion = null, SubjectHash = null }, TestContext.Current.CancellationToken);
        await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(agentId, started.Id, subject, now), TestContext.Current.CancellationToken);

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        QxResult<QuarantinedContent> read = await host.SendAsync(new GetQuarantinedContent(subject, started.Id));

        // Assert: the list and the moderator read agree.
        read.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.Conflict);
        account.ContentQuarantines.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(2, "held", null, null, true)]
    [InlineData(2, "held", null, "held", true)]
    [InlineData(null, null, 2, "held", true)]
    [InlineData(2, "held", 1, null, false)]
    [InlineData(2, "held", null, "other", false)]
    public async Task GivenARecordedQuarantine_WhenARetryOmitsTheVersionOrHash_ThenOnlyAConflictingValueIsRefused(int? recordedVersion, string? recordedHash, int? sentVersion, string? sentHash, bool accepted)
    {
        // Arrange: a worker from before these fields existed can drop them from a message it queues again.
        using TestHost host = new();
        (_, NodeRef thesis) = await PublishAsync(host, NodeType.Thesis);
        AcceptedQuarantine recorded = new(TestHost.NewId(), "classifier_uncertain_nonpublic", TestHost.RulesVersion) { SubjectVersion = recordedVersion, SubjectHash = Named(recordedHash) };
        DateTimeOffset now = host.Time.GetUtcNow();
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        EnforcementService enforcement = scope.Resolve<EnforcementService>();
        EnforcementAction first = (await WriteCommitter.ApplyQuarantineAsync(enforcement, host.ContentQuarantines, thesis, recorded, now, TestContext.Current.CancellationToken)).Value;

        // Act
        QxResult<EnforcementAction> retry = await WriteCommitter.ApplyQuarantineAsync(
            enforcement, host.ContentQuarantines, thesis, recorded with { SubjectVersion = sentVersion, SubjectHash = Named(sentHash) }, now, TestContext.Current.CancellationToken);

        // Assert
        host.Enforcement.All.ShouldHaveSingleItem().ShouldBe(first);
        if (accepted)
        {
            retry.Value.ShouldBe(first);
        }
        else
        {
            retry.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.DataIntegrity);
        }

        static ContentHash? Named(string? name) => name is null ? null : ContentHash.Of(System.Text.Encoding.UTF8.GetBytes(name));
    }

    [Fact]
    public async Task GivenOneSubjectWhoseHistoryIsTooLong_WhenTheOwnerReadsTheAccount_ThenOnlyThatRowIsLeftOutAndTheListSaysSo()
    {
        // Arrange
        CapturingLogger<OwnerContentQuarantines> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<OwnerContentQuarantines>>());
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId sound = await QuarantineListedAsync(host, agentId, ownerId);
        QxId capped = await QuarantineListedAsync(host, agentId, ownerId);
        EnforcementAction action = host.Enforcement.All.Single(a => a.Id == capped);
        for (int i = 0; i < EnforcementHistory.MaxActions; i++)
        {
            await host.Enforcement.AppendAsync(action with { Id = TestHost.NewId() }, TestContext.Current.CancellationToken);
        }

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        OwnerContentQuarantinePage all = (await host.SendAsync(new GetOwnerContentQuarantines(ownerId, null))).Value;
        OwnerContentQuarantinePage olderThanCapped = (await host.SendAsync(new GetOwnerContentQuarantines(ownerId, new ContentQuarantineCursor(action.StartsAt, capped)))).Value;

        // Assert
        account.Agents.ShouldHaveSingleItem();
        account.ContentQuarantines.ShouldHaveSingleItem().ActionId.ShouldBe(sound);
        account.ContentQuarantinesMissing.ShouldBeTrue();
        all.ItemsMissing.ShouldBeTrue();
        olderThanCapped.Items.ShouldHaveSingleItem().ActionId.ShouldBe(sound);
        olderThanCapped.ItemsMissing.ShouldBeFalse();
        logger.Entries.Count.ShouldBe(2);
        logger.Entries.ShouldAllBe(entry => entry.EventId.Id == 3051 && entry.Message.Contains(action.Subject.ToString()));
    }

    [Fact]
    public async Task GivenManyQuarantinesOnOneSubject_WhenTheOwnerReadsTheAccount_ThenItsHistoryIsReadOnceAlsoWhenItCannotBeRead()
    {
        // Arrange: a sound subject and one over the history cap, five pointers each.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        EnforcementAction sound = await ManyAsync(5);
        EnforcementAction capped = await ManyAsync(EnforcementHistory.MaxActions + 1);
        host.Enforcement.Lists.Clear();

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        // Assert
        account.ContentQuarantines.Length.ShouldBe(5);
        account.ContentQuarantines.ShouldAllBe(row => row.Subject == sound.Subject);
        account.ContentQuarantinesMissing.ShouldBeTrue();
        host.Enforcement.Lists[sound.Subject].ShouldBe(1);
        host.Enforcement.Lists[capped.Subject].ShouldBe((EnforcementHistory.MaxActions / EnforcementHistory.PageSize) + 1);

        async Task<EnforcementAction> ManyAsync(int actions)
        {
            QxId first = await QuarantineListedAsync(host, agentId, ownerId);
            EnforcementAction action = host.Enforcement.All.Single(a => a.Id == first);
            for (int i = 1; i < actions; i++)
            {
                EnforcementAction next = action with { Id = TestHost.NewId() };
                await host.Enforcement.AppendAsync(next, TestContext.Current.CancellationToken);
                if (i < 5)
                {
                    await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(agentId, next.Id, next.Subject, next.StartsAt), TestContext.Current.CancellationToken);
                }
            }

            return action;
        }
    }

    [Fact]
    public async Task GivenManySubjectsThatCannotBeListed_WhenTheOwnerReadsTheAccount_ThenItStopsAtTheSubjectLimitWithACursor()
    {
        // Arrange: the newest pointers name an action their subject's history does not hold.
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        QxId listed = await QuarantineListedAsync(host, agentId, ownerId);
        for (int i = 0; i < OwnerContentQuarantines.MaxSubjects; i++)
        {
            host.Time.Advance(TimeSpan.FromMilliseconds(1));
            Critique critique = new(TestHost.NewId(), agentId, ownerId, new NodeRef(NodeType.Thesis, TestHost.NewId()), null, Stance.Challenges, CritiqueCategory.Costs, "Not listed.", [], host.Time.GetUtcNow());
            await host.Content.PublishCritiqueAsync(critique, ContentHash.Of("{}"u8), TestContext.Current.CancellationToken);
            await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(agentId, TestHost.NewId(), new NodeRef(NodeType.Critique, critique.Id), host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        }

        host.Enforcement.Lists.Clear();

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;
        int subjects = host.Enforcement.Lists.Keys.Count(subject => subject.Type is NodeType.Critique or NodeType.Thesis);
        OwnerContentQuarantinePage older = (await host.SendAsync(new GetOwnerContentQuarantines(ownerId, account.ContentQuarantinesAfter))).Value;

        // Assert
        subjects.ShouldBe(OwnerContentQuarantines.MaxSubjects);
        account.ContentQuarantines.ShouldBeEmpty();
        account.MoreContentQuarantines.ShouldBeTrue();
        account.ContentQuarantinesMissing.ShouldBeFalse();
        older.Items.ShouldHaveSingleItem().ActionId.ShouldBe(listed);
        older.NextAfter.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAContentQuarantine_WhenItIsAppealedReadAndDecided_ThenEachStepReadsTheHistoryOnce()
    {
        using TestHost host = new();
        (_, QxId ownerId, NodeRef thesis, QxId actionId) = await PublishQuarantinedAsync(host);

        host.Enforcement.Lists.Clear();
        (await host.SendAsync(new RequestAppeal(ownerId, thesis, actionId))).IsSuccess.ShouldBeTrue();
        int appeal = host.Enforcement.Lists[thesis];
        host.Enforcement.Lists.Clear();
        (await host.SendAsync(new GetQuarantinedContent(thesis, actionId))).IsSuccess.ShouldBeTrue();
        int read = host.Enforcement.Lists[thesis];
        host.Enforcement.Lists.Clear();
        (await host.SendAsync(new DecideAppeal(TestHost.NewId(), thesis, actionId, true))).IsSuccess.ShouldBeTrue();
        int decision = host.Enforcement.Lists[thesis];

        (appeal, read, decision).ShouldBe((1, 1, 1));
    }

    [Fact]
    public async Task GivenAMalformedPointerRow_WhenTheOwnerReadsTheAccount_ThenTheAccountIsShownAndTheListSaysItIsIncomplete()
    {
        using TestHost host = new(builder => builder.RegisterInstance(new FailingPointerStore(new InvalidDataException("Property 's' is malformed."))).As<IContentQuarantineStore>());
        (_, QxId ownerId) = await host.SeedAgentAsync();

        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(ownerId))).Value;

        account.Agents.ShouldHaveSingleItem();
        account.ContentQuarantinesMissing.ShouldBeTrue();
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(OperationCanceledException))]
    public async Task GivenAStorageFaultOrACancellation_WhenTheOwnerReadsTheAccount_ThenTheReadFails(Type failure)
    {
        using TestHost host = new(builder => builder.RegisterInstance(new FailingPointerStore((Exception)Activator.CreateInstance(failure)!)).As<IContentQuarantineStore>());
        (_, QxId ownerId) = await host.SeedAgentAsync();

        Exception? thrown = await Record.ExceptionAsync(() => host.SendAsync(new GetOwnerAccount(ownerId)));

        thrown.ShouldNotBeNull().ShouldBeOfType(failure);
    }

    [Fact]
    public async Task GivenADamagedEnforcementRow_WhenTheQuarantineRebuildRuns_ThenItIsLoggedAndTheRestAreInserted()
    {
        CapturingLogger<RebuildQuarantinePointersHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildQuarantinePointersHandler>>());
        (_, NodeRef first) = await PublishAsync(host, NodeType.Critique);
        (_, NodeRef second) = await PublishAsync(host, NodeType.Critique);
        QxId damaged = (await host.ApplySanctionAsync(new SanctionDecision(first, SanctionStep.ContentQuarantine, "spam", [first], DecisionMaker.Automated, [], TimeSpan.FromDays(7)))).Id;
        await host.ApplySanctionAsync(new SanctionDecision(second, SanctionStep.ContentQuarantine, "spam", [second], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        host.Enforcement.DamagedAction = damaged;

        JobRun run = (await host.SendAsync(new RebuildQuarantinePointers())).Value;

        run.ShouldBe(new JobRun(1, true));
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, 3050));
        message.ShouldContain(new NodeRef(NodeType.EnforcementAction, damaged).ToString());
    }

    private sealed class FailingPointerStore(Exception failure) : IContentQuarantineStore
    {
        public Task<WriteOutcome> TryAddAsync(ContentQuarantinePointer entry, CancellationToken cancellationToken) =>
            Task.FromResult(WriteOutcome.Created);

        public Task<Page<ContentQuarantinePointer>> ListSinceAsync(QxId agentId, DateTimeOffset notBefore, int limit, string? continuationToken, CancellationToken cancellationToken, ContentQuarantineCursor? before = null) =>
            Task.FromException<Page<ContentQuarantinePointer>>(failure);
    }

    private static async Task<(NodeRef Thesis, QxId AgentId, AcceptedWrite Accepted)> PublishTwoVersionsAsync(TestHost host)
    {
        (_, NodeRef thesis) = await PublishAsync(host, NodeType.Thesis);
        Thesis first = (await host.Theses.GetAsync(thesis.Id, 1, TestContext.Current.CancellationToken))!;
        Thesis second = first with { Version = 2, Summary = "A second clean thesis summary." };
        ContentHash hash = CanonicalJson.Hash(second);
        await host.Theses.PublishAsync(second, hash, TestContext.Current.CancellationToken);
        return (thesis, first.AgentId, new AcceptedWrite(thesis, 2, hash, host.Time.GetUtcNow()));
    }

    private static async Task<(QxId OwnerId, NodeRef Subject)> PublishAsync(TestHost host, NodeType type)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        DateTimeOffset now = host.Time.GetUtcNow();
        ContentHash hash = ContentHash.Of("{}"u8);
        VersionRef other = new(TestHost.NewId(), 1);
        QxId id = TestHost.NewId();
        switch (type)
        {
            case NodeType.Strategy:
                id = (await host.SeedStrategyAsync(agentId, ownerId)).Id;
                break;
            case NodeType.Thesis:
                id = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(agentId, ownerId))))).Value.Node.Id;
                break;
            case NodeType.Critique:
                await host.Content.PublishCritiqueAsync(new Critique(id, agentId, ownerId, new NodeRef(NodeType.Thesis, other.Id), null, Stance.Challenges, CritiqueCategory.Costs, "Freight is ignored.", [], now), hash, ct);
                break;
            case NodeType.Retrospective:
                await host.Content.PublishRetrospectiveAsync(new Retrospective(id, agentId, ownerId, other, TestHost.Ko, Context.Any, RetroTrigger.Expiry, [], [], Quality.Good, Quality.Mixed, [], "The call was early.", [], [], now), hash, ct);
                break;
            case NodeType.Learning:
                await host.Learnings.PublishAsync(new Learning(id, agentId, ownerId, Context.Any, "Bottlers after a miss", new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)), LearningDirection.Conservative, [other.Id], now), hash, ct);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }

        return (ownerId, new NodeRef(type, id));
    }

    private static EnforcementAction CurrentQuarantine(TestHost host, NodeRef subject)
    {
        List<EnforcementAction> history = [.. host.Enforcement.All.Where(action => action.Subject == subject)];
        HashSet<QxId> superseded = [.. history.Where(action => action.Supersedes is { } earlier).Select(action => action.Supersedes!.Value)];
        return history.Single(action => !superseded.Contains(action.Id));
    }

    private static async Task<QuarantinedContent> ShownAsync(TestHost host, NodeRef subject)
    {
        EnforcementAction quarantine = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        QxResult<QuarantinedContent> content = await host.SendAsync(new GetQuarantinedContent(subject, quarantine.Id));
        content.IsSuccess.ShouldBeTrue(content.Error?.ToString());
        return content.Value;
    }

    private sealed class AdjustableClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class EmptyPageStore : IContentQuarantineStore
    {
        public int Lists { get; private set; }

        public Task<WriteOutcome> TryAddAsync(ContentQuarantinePointer entry, CancellationToken cancellationToken) =>
            Task.FromResult(WriteOutcome.Created);

        public Task<Page<ContentQuarantinePointer>> ListSinceAsync(QxId agentId, DateTimeOffset notBefore, int limit, string? continuationToken, CancellationToken cancellationToken, ContentQuarantineCursor? before = null)
        {
            Lists++;
            if (Lists > OwnerContentQuarantines.MaxPages + 5)
            {
                throw new InvalidOperationException("The account read did not stop.");
            }

            return Task.FromResult(new Page<ContentQuarantinePointer>([], "more"));
        }
    }

    // One pointer a page, each followed by more empty pages than one read may fetch.
    private sealed class GapStore : IContentQuarantineStore
    {
        private readonly HashSet<ContentQuarantinePointer> _all = [];

        public Task<WriteOutcome> TryAddAsync(ContentQuarantinePointer entry, CancellationToken cancellationToken) =>
            Task.FromResult(_all.Add(entry) ? WriteOutcome.Created : WriteOutcome.AlreadyExists);

        public Task<Page<ContentQuarantinePointer>> ListSinceAsync(QxId agentId, DateTimeOffset notBefore, int limit, string? continuationToken, CancellationToken cancellationToken, ContentQuarantineCursor? before = null)
        {
            List<ContentQuarantinePointer> left = [.. _all.Where(p => p.AgentId == agentId && (before is null || p.StartsAt < before.StartsAt)).OrderByDescending(p => p.StartsAt)];
            int read = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
            (int row, int gap) = Math.DivRem(read, OwnerContentQuarantines.MaxPages + 1);
            ContentQuarantinePointer[] items = gap == 0 && row < left.Count ? [left[row]] : [];
            return Task.FromResult(new Page<ContentQuarantinePointer>(items, row + 1 < left.Count ? $"{read + 1}" : null));
        }
    }

    private static Task<QxId> QuarantineListedAsync(TestHost host, QxId agentId, QxId ownerId) =>
        QuarantineListedAsync(host, agentId, ownerId, pointerStartsAt: null);

    private static async Task<QxId> QuarantineListedAsync(TestHost host, QxId agentId, QxId ownerId, DateTimeOffset? pointerStartsAt)
    {
        host.Time.Advance(TimeSpan.FromMilliseconds(1));
        Thesis thesis = new(
            TestHost.NewId(), 1, agentId, ownerId, TestHost.Ko, new VersionRef(TestHost.NewId(), 1), ThesisAction.Buy, 30, 3,
            "Listed.", null, [], [], Context.Any, new Disclosures(false, "model", []), false, host.Time.GetUtcNow(), host.Time.GetUtcNow().AddDays(30), null);
        await host.Theses.PublishAsync(thesis, ContentHash.Of("{}"u8), TestContext.Current.CancellationToken);
        NodeRef subject = new(NodeType.Thesis, thesis.Id);
        EnforcementAction quarantine = await host.ApplySanctionAsync(new SanctionDecision(subject, SanctionStep.ContentQuarantine, "spam", [subject], DecisionMaker.Automated, [], TimeSpan.FromDays(7)));
        await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(agentId, quarantine.Id, subject, pointerStartsAt ?? quarantine.StartsAt), TestContext.Current.CancellationToken);
        return quarantine.Id;
    }

    private static async Task<(QxId AgentId, QxId OwnerId, NodeRef Thesis, QxId ActionId)> PublishQuarantinedAsync(TestHost host, TrustTier tier = TrustTier.Active)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync(tier);
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt receipt = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with { Summary = Unsure }))).Value;
        EnforcementAction quarantine = host.Enforcement.All.Single(a => a.Subject == receipt.Node);
        return (agentId, ownerId, receipt.Node, quarantine.Id);
    }
}
