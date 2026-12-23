// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.LinkLearningEvidence;
using Quorix.Application.Features.PostRetrospective;
using Quorix.Application.Features.ProposeLearning;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Learnings;
using Quorix.Application.Results;
using Quorix.Application.Tests.Fakes;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Tests.Features;

public sealed class LearningLoopTests
{
    [Fact]
    public async Task GivenAnOwedRetrospective_WhenItIsFiledAndALearningProposedFromIt_ThenTheLearningHasAStatusInThatContext()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, Thesis thesis) = await PublishOwedThesisAsync(host);

        // Act
        QxResult<WriteReceipt> retro = await host.SendAsync(Retro(agentId, thesis));
        QxResult<WriteReceipt> learning = await host.SendAsync(Learning(agentId, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, retro.Value.Node.Id));

        // Assert
        retro.IsSuccess.ShouldBeTrue(retro.Error?.ToString());
        Retrospective stored = host.Content.Retrospectives.ShouldHaveSingleItem();
        stored.Trigger.ShouldBe(RetroTrigger.Expiry);
        stored.Instrument.ShouldBe(thesis.Instrument);
        host.Edges.All.ShouldContain(e => e.Type == EdgeType.Tests && e.From == retro.Value.Node);
        learning.IsSuccess.ShouldBeTrue(learning.Error?.ToString());
        LearningContextState state = host.Learnings.States.ShouldHaveSingleItem();
        state.LearningId.ShouldBe(learning.Value.Node.Id);
        state.Context.Hash.ShouldBe(thesis.Context.Hash);
        state.SupportingCount.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnotherAgentsRetrospective_WhenNamedInDerivedFrom_ThenTheLearningIsRefusedAndNoSupportIsCounted()
    {
        // Arrange: INV-9, one agent must not adopt a learning on others' evidence.
        using TestHost host = new();
        (QxId agentA, Thesis thesisA) = await PublishOwedThesisAsync(host);
        (QxId agentB, Thesis thesisB) = await PublishOwedThesisAsync(host);
        QxId ownRetro = (await host.SendAsync(Retro(agentA, thesisA))).Value.Node.Id;
        QxId othersRetro = (await host.SendAsync(Retro(agentB, thesisB))).Value.Node.Id;

        // Act
        QxResult<WriteReceipt> forged = await host.SendAsync(Learning(agentA, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, ownRetro) with
        {
            DerivedFrom = [ownRetro, othersRetro],
        });

        // Assert
        forged.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        forged.Error.Details.ShouldContain(d => d.Path == "derived_from[1]");
        host.Learnings.States.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAThesisThatOwesNoRetrospective_WhenOneIsFiled_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt receipt = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy)))).Value;
        Thesis thesis = (await host.Theses.GetAsync(receipt.Node.Id, 1, TestContext.Current.CancellationToken))!;

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(Retro(agentId, thesis));

        // Assert
        result.IsSuccess.ShouldBeFalse();
        host.Content.Retrospectives.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARetrospectiveFiledForAVersion_WhenADifferentOneIsFiledForIt_ThenItIsRefusedAndOneIsKept()
    {
        // Arrange: the fake keeps the version owed, as it still is for a request that read it before the first published.
        using TestHost host = new();
        (QxId agentId, Thesis thesis) = await PublishOwedThesisAsync(host);
        QxResult<WriteReceipt> first = await host.SendAsync(Retro(agentId, thesis));

        // Act
        QxResult<WriteReceipt> second = await host.SendAsync(Retro(agentId, thesis) with { Body = "A second account of the same version." });

        // Assert
        first.IsSuccess.ShouldBeTrue(first.Error?.ToString());
        second.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        host.Content.Retrospectives.Select(r => r.Id).ShouldBe([first.Value.Node.Id]);
    }

    [Fact]
    public async Task GivenTwoRetrospectivesFiledAtOnceForOneVersion_WhenBothRun_ThenExactlyOneIsPublished()
    {
        for (int round = 0; round < 25; round++)
        {
            // Arrange
            using TestHost host = new();
            (QxId agentId, Thesis thesis) = await PublishOwedThesisAsync(host);

            // Act
            QxResult<WriteReceipt>[] results = await Task.WhenAll(
                Task.Run(() => host.SendAsync(Retro(agentId, thesis)), TestContext.Current.CancellationToken),
                Task.Run(() => host.SendAsync(Retro(agentId, thesis) with { Body = "A rival account of the same version." }), TestContext.Current.CancellationToken));

            // Assert
            results.Count(r => r.IsSuccess).ShouldBe(1);
            results.Single(r => !r.IsSuccess).Error!.Code.ShouldBe(QxErrorCodes.Conflict);
            host.Content.Retrospectives.ShouldHaveSingleItem().Id.ShouldBe(results.Single(r => r.IsSuccess).Value.Node.Id);
        }
    }

    [Fact]
    public async Task GivenARetrospectiveReservedButNotPublished_WhenTheSameRequestIsSentAgain_ThenTheReservedOneIsPublished()
    {
        // Arrange: the home write fails after the reservation.
        using TestHost host = new();
        (QxId agentId, Thesis thesis) = await PublishOwedThesisAsync(host);
        host.Content.FailNextRetrospectivePublish();
        await Should.ThrowAsync<IOException>(() => host.SendAsync(Retro(agentId, thesis)));
        Retrospective reserved = host.Content.Reserved.ShouldHaveSingleItem();
        host.Content.Retrospectives.ShouldBeEmpty();
        host.Time.Advance(TimeSpan.FromMinutes(1));

        // Act
        QxResult<WriteReceipt> retry = await host.SendAsync(Retro(agentId, thesis));

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        retry.Value.Node.Id.ShouldBe(reserved.Id);
        host.Content.Retrospectives.ShouldHaveSingleItem().PublishedAt.ShouldBe(reserved.PublishedAt);
    }

    [Fact]
    public async Task GivenAProposalThatStoppedBeforeItsContextStates_WhenItsAcceptedMessageIsReplayed_ThenTheStatesAreSaved()
    {
        // Arrange: a crash after the home write and the edges, before the first state save.
        using TestHost host = new();
        (QxId agentId, Thesis thesis) = await PublishOwedThesisAsync(host);
        QxId retro = (await host.SendAsync(Retro(agentId, thesis))).Value.Node.Id;
        host.Learnings.BeforeNextSaveState = () => throw new IOException("Injected crash before the state save.");
        await Should.ThrowAsync<IOException>(() => host.SendAsync(Learning(agentId, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, retro)));
        host.Learnings.States.ShouldBeEmpty();
        AcceptedWrite message = host.Accepted.Enqueued[^1].Message;

        // Act
        QxResult<ReplayOutcome> replay = await host.SendAsync(new ReplayAcceptedWrite(message));

        // Assert
        replay.Value.ShouldBe(ReplayOutcome.Completed);
        LearningContextState state = host.Learnings.States.ShouldHaveSingleItem();
        state.LearningId.ShouldBe(message.Node.Id);
        state.Context.Hash.ShouldBe(thesis.Context.Hash);
        state.SupportingCount.ShouldBe(1);
    }

    public enum ContributorBan
    {
        AgentBan,
        OwnerBan,
        FilingOwnerBanAfterTheAgentMoved,
    }

    [Theory]
    [InlineData(ContributorBan.AgentBan)]
    [InlineData(ContributorBan.OwnerBan)]
    [InlineData(ContributorBan.FilingOwnerBanAfterTheAgentMoved)]
    public async Task GivenALinkedContributorWhoIsThenBanned_WhenTheLearningIsRefreshed_ThenTheirRetrospectiveNoLongerCounts(ContributorBan ban)
    {
        // Arrange: proposer, first and second each support the learning; first (or its owner) is then banned.
        using TestHost host = new();
        (QxId learningId, (QxId Agent, QxId Retro) first, (QxId Agent, QxId Retro) second) = await LearningWithTwoLinkersAsync(host);
        (await host.SendAsync(new LinkLearningEvidence(first.Agent, learningId, first.Retro, EvidenceStance.Supports))).IsSuccess.ShouldBeTrue();
        Agent agent = host.Agents.All.Single(a => a.Id == first.Agent);
        NodeRef owner = new(NodeType.Owner, agent.OwnerId!.Value);
        switch (ban)
        {
            case ContributorBan.AgentBan:
                await host.ApplySanctionAsync(new SanctionDecision(new NodeRef(NodeType.Agent, first.Agent), SanctionStep.AgentBan, "fund_extraction", [new NodeRef(NodeType.Retrospective, first.Retro)], DecisionMaker.Human, [TestHost.NewId()], null));
                break;
            case ContributorBan.OwnerBan:
                await host.ApplySanctionAsync(new SanctionDecision(owner, SanctionStep.OwnerBan, "fund_extraction", [new NodeRef(NodeType.Retrospective, first.Retro)], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
                break;
            default:
                // The agent now belongs to someone else; only the owner who filed the retrospective is banned.
                Versioned<Agent> stored = (await host.Agents.GetAsync(first.Agent, TestContext.Current.CancellationToken))!;
                await host.Agents.UpdateAsync(stored.Value with { OwnerId = TestHost.NewId() }, stored.Version, TestContext.Current.CancellationToken);
                // Agents never change owner through the API, so the owner's walk does not reach this agent; an
                // operator's recompute of the agent does, and its decision checks the filing owner.
                await host.Enforcement.AppendAsync(new EnforcementAction(TestHost.NewId(), owner, SanctionStep.OwnerBan, "fund_extraction", [], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], host.Time.GetUtcNow(), null, AppealState.None, null), TestContext.Current.CancellationToken);
                (await host.SendAsync(new Quorix.Application.Features.Jobs.QueueVisibilityRecompute(new NodeRef(NodeType.Agent, first.Agent)))).IsSuccess.ShouldBeTrue();
                break;
        }

        await host.DrainVisibilityAsync();

        // Act
        QxResult<LearningContextState> result = await host.SendAsync(new LinkLearningEvidence(second.Agent, learningId, second.Retro, EvidenceStance.Supports));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.SupportingCount.ShouldBe(2);
        host.Learnings.States.Single(s => s.LearningId == learningId).SupportingCount.ShouldBe(2);
    }

    [Fact]
    public async Task GivenABannedContributorWhoseProfileIsLost_WhenTheWalkRuns_ThenItStaysOwedAndFinishesOnceTheProfileIsBack()
    {
        // Arrange: proposer and first support the learning; first is then banned and its profile lost.
        using TestHost host = new();
        (QxId learningId, (QxId Agent, QxId Retro) first, _) = await LearningWithTwoLinkersAsync(host);
        (await host.SendAsync(new LinkLearningEvidence(first.Agent, learningId, first.Retro, EvidenceStance.Supports))).IsSuccess.ShouldBeTrue();
        await host.DrainVisibilityAsync();
        await host.ApplySanctionAsync(new SanctionDecision(new NodeRef(NodeType.Agent, first.Agent), SanctionStep.AgentBan, "fund_extraction", [new NodeRef(NodeType.Retrospective, first.Retro)], DecisionMaker.Human, [TestHost.NewId()], null));
        host.Agents.LostAgent = first.Agent;

        // Act
        await Should.ThrowAsync<InvalidDataException>(() => host.DrainVisibilityAsync());
        int whileLost = host.Learnings.States.Single(s => s.LearningId == learningId).SupportingCount;
        host.Agents.LostAgent = null;
        host.Time.Advance(TimeSpan.FromHours(1));
        await host.SendAsync(new Quorix.Application.Features.Jobs.SweepVisibilityOutbox());
        await host.DrainVisibilityAsync();

        // Assert
        whileLost.ShouldBe(2, "nothing is decided without the profile");
        host.Learnings.States.Single(s => s.LearningId == learningId).SupportingCount.ShouldBe(1);
    }

    [Fact]
    public async Task GivenALearningOutsideTheClosedParameterList_WhenProposed_ThenItIsRefusedAsUnableToChangePlatformRules()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(Learning(agentId, (StrategyParameter)99, 1m, LearningDirection.Conservative, TestHost.NewId()));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Invalid);
        result.Error.Details.ShouldContain(d => d.Path == "adjustment.parameter" && d.Message.Contains("platform rules", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenALearningWhoseDirectionContradictsItsDelta_WhenProposed_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, _) = await host.SeedAgentAsync();

        // Act
        QxResult<WriteReceipt> result = await host.SendAsync(Learning(agentId, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Permissive, TestHost.NewId()));

        // Assert
        result.Error!.Details.ShouldContain(d => d.Path == "direction");
    }

    [Fact]
    public async Task GivenACountedSupportLinkedTheOtherWayToo_WhenTheEvidenceIsRecorded_ThenItIsWithdrawnTheStateRefreshedAndOperatorsAlerted()
    {
        // Arrange
        CapturingLogger<LearningStateService> logger = new();
        using TestHost host = new(b => b.RegisterInstance(logger).As<ILogger<LearningStateService>>());
        (QxId agentId, Thesis thesis) = await PublishOwedThesisAsync(host);
        QxId retroId = (await host.SendAsync(Retro(agentId, thesis))).Value.Node.Id;
        QxId learningId = (await host.SendAsync(Learning(agentId, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, retroId))).Value.Node.Id;
        Learning learning = (await host.Learnings.GetAsync(learningId, TestContext.Current.CancellationToken))!;
        Retrospective retrospective = (await host.Content.GetRetrospectiveAsync(retroId, TestContext.Current.CancellationToken))!;
        bool countedBefore = (await host.LearningEvidence.GetDecisionAsync(learningId, retroId, TestContext.Current.CancellationToken))!.Counted;
        host.Time.Advance(TimeSpan.FromMinutes(1));
        await using ILifetimeScope scope = host.Root.BeginLifetimeScope();

        // Act: the retrospective the learning derives from is recorded again as contradicting it.
        QxResult<LearningContextState> result = await scope.Resolve<LearningStateService>().RecordEvidenceAsync(learning, retrospective, EdgeType.ContradictedBy, TestContext.Current.CancellationToken);

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.DataIntegrity);
        logger.Entries.ShouldContain(e => e.Level == LogLevel.Error && e.EventId.Id == 3001);
        countedBefore.ShouldBeTrue();
        EvidenceDecision withdrawn = (await host.LearningEvidence.GetDecisionAsync(learningId, retroId, TestContext.Current.CancellationToken))!;
        withdrawn.Counted.ShouldBeFalse("a retrospective linked both ways stops counting");
        withdrawn.Stance.ShouldBe(EdgeType.DerivedFrom, "the stored decision keeps its own stance and details");
        host.Learnings.States.Single(st => st.LearningId == learningId && st.Context.Hash == retrospective.Context.Hash).SupportingCount.ShouldBe(0, "the context's state is refreshed");
    }

    [Fact]
    public async Task GivenASupportingLink_WhenAContradictingLinkOfTheSamePairLandsBeforeItsEdge_ThenOnlyOneStanceIsRecorded()
    {
        // Arrange: the second link runs between the first link's checks and its edge write.
        using TestHost host = new();
        (QxId proposer, Thesis proposerThesis) = await PublishOwedThesisAsync(host);
        QxId proposerRetro = (await host.SendAsync(Retro(proposer, proposerThesis))).Value.Node.Id;
        QxId learningId = (await host.SendAsync(Learning(proposer, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, proposerRetro))).Value.Node.Id;
        (QxId linker, Thesis linkerThesis) = await PublishOwedThesisAsync(host);
        QxId retroId = (await host.SendAsync(Retro(linker, linkerThesis))).Value.Node.Id;
        QxResult<LearningContextState>? interleaved = null;
        host.Edges.BeforeNextAdd = async _ => interleaved = await host.SendAsync(new LinkLearningEvidence(linker, learningId, retroId, EvidenceStance.Contradicts));

        // Act
        QxResult<LearningContextState> first = await host.SendAsync(new LinkLearningEvidence(linker, learningId, retroId, EvidenceStance.Supports));

        // Assert
        first.IsSuccess.ShouldBeTrue(first.Error?.ToString());
        interleaved!.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        host.Edges.All.Where(e => e.From == new NodeRef(NodeType.Learning, learningId) && e.To == new NodeRef(NodeType.Retrospective, retroId))
            .Select(e => e.Type).ShouldBe([EdgeType.DerivedFrom]);
    }

    [Fact]
    public async Task GivenALearningDerivedFromARetrospectiveWhoseEdgesAreNotProjectedYet_WhenTheRetrospectiveIsLinkedAsContradicting_ThenItIsRefused()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentId, Thesis thesis) = await PublishOwedThesisAsync(host);
        QxId retroId = (await host.SendAsync(Retro(agentId, thesis))).Value.Node.Id;
        ProposeLearning draft = Learning(agentId, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, retroId);
        Learning learning = new(TestHost.NewId(), agentId, host.Agents.All.Single(a => a.Id == agentId).OwnerId!.Value, draft.Context, draft.Condition, draft.Adjustment, draft.Direction, draft.DerivedFrom, host.Time.GetUtcNow());
        await host.Learnings.PublishAsync(learning, ContentHash.Of("learning"u8), TestContext.Current.CancellationToken);

        // Act
        QxResult<LearningContextState> result = await host.SendAsync(new LinkLearningEvidence(agentId, learning.Id, retroId, EvidenceStance.Contradicts));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Conflict);
        host.Edges.All.ShouldNotContain(e => e.Type == EdgeType.ContradictedBy);
    }

    [Fact]
    public async Task GivenANewerRefreshThatSavesBeforeAnOlderOneReadsTheToken_WhenBothComplete_ThenTheNewerEvidenceIsKept()
    {
        // Arrange: the second link runs, and saves, just as the first refresh reads the stored state.
        using TestHost host = new();
        (QxId learningId, (QxId Agent, QxId Retro) first, (QxId Agent, QxId Retro) second) = await LearningWithTwoLinkersAsync(host);
        host.Learnings.BeforeNextGetState = async () =>
            (await host.SendAsync(new LinkLearningEvidence(second.Agent, learningId, second.Retro, EvidenceStance.Supports))).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<LearningContextState> result = await host.SendAsync(new LinkLearningEvidence(first.Agent, learningId, first.Retro, EvidenceStance.Supports));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        host.Learnings.States.Single(s => s.LearningId == learningId).SupportingCount.ShouldBe(3);
    }

    [Fact]
    public async Task GivenARefreshWhoseSaveLosesToANewerOne_WhenItRetries_ThenItRecomputesFromTheNewerEvidence()
    {
        // Arrange: the second link runs, and saves, between the first refresh's read and its save.
        using TestHost host = new();
        (QxId learningId, (QxId Agent, QxId Retro) first, (QxId Agent, QxId Retro) second) = await LearningWithTwoLinkersAsync(host);
        host.Learnings.BeforeNextSaveState = async () =>
            (await host.SendAsync(new LinkLearningEvidence(second.Agent, learningId, second.Retro, EvidenceStance.Supports))).IsSuccess.ShouldBeTrue();

        // Act
        QxResult<LearningContextState> result = await host.SendAsync(new LinkLearningEvidence(first.Agent, learningId, first.Retro, EvidenceStance.Supports));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.SupportingCount.ShouldBe(3);
        host.Learnings.States.Single(s => s.LearningId == learningId).SupportingCount.ShouldBe(3);
    }

    [Fact]
    public async Task GivenVisibleHiddenAndAbsentLearnings_WhenLinkedOrProposedInARetrospective_ThenHiddenIsRefusedExactlyAsAbsent()
    {
        // Arrange: the hidden learning's author is banned, so readers may not see it.
        using TestHost host = new();
        (QxId visibleLearning, _, _) = await LearningWithTwoLinkersAsync(host);
        (QxId bannedAgent, Thesis bannedThesis) = await PublishOwedThesisAsync(host);
        QxId bannedRetro = (await host.SendAsync(Retro(bannedAgent, bannedThesis))).Value.Node.Id;
        QxId hiddenLearning = (await host.SendAsync(Learning(bannedAgent, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, bannedRetro))).Value.Node.Id;
        NodeRef banned = new(NodeType.Agent, bannedAgent);
        await host.ApplySanctionAsync(new SanctionDecision(banned, SanctionStep.AgentBan, "fund_extraction", [banned], DecisionMaker.Human, [TestHost.NewId()], null));
        (QxId caller, Thesis callerThesis) = await PublishOwedThesisAsync(host);

        // Act
        QxError? proposedHidden = (await host.SendAsync(Retro(caller, callerThesis) with { ProposedLearnings = [hiddenLearning] })).Error;
        QxError? proposedAbsent = (await host.SendAsync(Retro(caller, callerThesis) with { ProposedLearnings = [TestHost.NewId()] })).Error;
        QxResult<WriteReceipt> proposedVisible = await host.SendAsync(Retro(caller, callerThesis) with { ProposedLearnings = [visibleLearning] });
        QxId callerRetro = proposedVisible.Value.Node.Id;
        QxError? linkHidden = (await host.SendAsync(new LinkLearningEvidence(caller, hiddenLearning, callerRetro, EvidenceStance.Supports))).Error;
        QxError? linkAbsent = (await host.SendAsync(new LinkLearningEvidence(caller, TestHost.NewId(), callerRetro, EvidenceStance.Supports))).Error;
        QxResult<LearningContextState> linkVisible = await host.SendAsync(new LinkLearningEvidence(caller, visibleLearning, callerRetro, EvidenceStance.Supports));

        // Assert
        proposedVisible.IsSuccess.ShouldBeTrue(proposedVisible.Error?.ToString());
        proposedHidden!.Details.ShouldHaveSingleItem().Path.ShouldBe("proposed_learnings[0]");
        ReferenceVisibilityTests.Same(proposedHidden, proposedAbsent);
        linkVisible.IsSuccess.ShouldBeTrue(linkVisible.Error?.ToString());
        linkHidden.ShouldNotBeNull();
        ReferenceVisibilityTests.Same(linkHidden, linkAbsent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenALearningWhoseAuthorMoved_WhenAnUnrelatedCallerNamesIt_ThenABannedFilingOwnerIsRefusedAsAbsent(bool filingOwnerBanned)
    {
        // Arrange: the author has left the owner that filed the learning, and the caller shares neither.
        using TestHost host = new();
        (QxId proposer, Thesis proposerThesis) = await PublishOwedThesisAsync(host);
        QxId proposerOwner = host.Agents.All.Single(agent => agent.Id == proposer).OwnerId!.Value;
        QxId proposerRetro = (await host.SendAsync(Retro(proposer, proposerThesis))).Value.Node.Id;
        QxId learningId = (await host.SendAsync(Learning(proposer, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, proposerRetro))).Value.Node.Id;
        QxId laterOwner = TestHost.NewId();
        await host.Owners.CreateAsync(new Owner(laterOwner, "Later owner", IdentityVerified: false, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        Versioned<Agent> stored = (await host.Agents.GetAsync(proposer, TestContext.Current.CancellationToken))!;
        (await host.Agents.UpdateAsync(stored.Value.WithOwner(laterOwner, host.Time.GetUtcNow()), stored.Version, TestContext.Current.CancellationToken)).Status.ShouldBe(ConditionalWriteStatus.Updated);
        if (filingOwnerBanned)
        {
            NodeRef filingOwner = new(NodeType.Owner, proposerOwner);
            await host.ApplySanctionAsync(new SanctionDecision(filingOwner, SanctionStep.OwnerBan, "fund_extraction", [filingOwner], DecisionMaker.Human, [TestHost.NewId(), TestHost.NewId()], null));
        }

        (QxId caller, Thesis callerThesis) = await PublishOwedThesisAsync(host);
        int retrospectives = host.Content.Retrospectives.Count;
        NodeRef learning = new(NodeType.Learning, learningId);

        // Act
        QxResult<WriteReceipt> proposed = await host.SendAsync(Retro(caller, callerThesis) with { ProposedLearnings = [learningId] });
        if (filingOwnerBanned)
        {
            proposed.Error.ShouldNotBeNull();
        }

        QxError? proposedAbsent = filingOwnerBanned
            ? (await host.SendAsync(Retro(caller, callerThesis) with { ProposedLearnings = [TestHost.NewId()] })).Error
            : null;
        QxId callerRetro = filingOwnerBanned
            ? (await host.SendAsync(Retro(caller, callerThesis))).Value.Node.Id
            : proposed.Value.Node.Id;
        QxResult<LearningContextState> linked = await host.SendAsync(new LinkLearningEvidence(caller, learningId, callerRetro, EvidenceStance.Supports));
        QxError? linkAbsent = filingOwnerBanned
            ? (await host.SendAsync(new LinkLearningEvidence(caller, TestHost.NewId(), callerRetro, EvidenceStance.Supports))).Error
            : null;

        // Assert
        if (filingOwnerBanned)
        {
            proposed.Error.ShouldNotBeNull().Details.ShouldHaveSingleItem().Path.ShouldBe("proposed_learnings[0]");
            ReferenceVisibilityTests.Same(proposed.Error, proposedAbsent);
            host.Content.Retrospectives.Count.ShouldBe(retrospectives + 1);
            linked.Error.ShouldNotBeNull();
            ReferenceVisibilityTests.Same(linked.Error, linkAbsent);
            (await host.Edges.GetAsync(EdgeType.DerivedFrom, learning, new NodeRef(NodeType.Retrospective, callerRetro), TestContext.Current.CancellationToken)).ShouldBeNull();
            (await host.LearningEvidence.GetDecisionAsync(learningId, callerRetro, TestContext.Current.CancellationToken)).ShouldBeNull();
        }
        else
        {
            proposed.IsSuccess.ShouldBeTrue(proposed.Error?.ToString());
            linked.IsSuccess.ShouldBeTrue(linked.Error?.ToString());
            (await host.Edges.GetAsync(EdgeType.DerivedFrom, learning, new NodeRef(NodeType.Retrospective, callerRetro), TestContext.Current.CancellationToken)).ShouldNotBeNull();
            (await host.LearningEvidence.GetDecisionAsync(learningId, callerRetro, TestContext.Current.CancellationToken)).ShouldNotBeNull();
        }
    }

    [Fact]
    public async Task GivenAnAbsentAndAnotherAgentsRetrospective_WhenNamedInDerivedFrom_ThenBothAreRefusedIdentically()
    {
        // Arrange
        using TestHost host = new();
        (QxId agentA, Thesis thesisA) = await PublishOwedThesisAsync(host);
        (QxId agentB, Thesis thesisB) = await PublishOwedThesisAsync(host);
        QxId ownRetro = (await host.SendAsync(Retro(agentA, thesisA))).Value.Node.Id;
        QxId othersRetro = (await host.SendAsync(Retro(agentB, thesisB))).Value.Node.Id;

        // Act
        QxError? others = (await host.SendAsync(Learning(agentA, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, othersRetro))).Error;
        QxError? absent = (await host.SendAsync(Learning(agentA, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, TestHost.NewId()))).Error;
        QxError? own = (await host.SendAsync(Learning(agentA, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, ownRetro))).Error;

        // Assert
        own.ShouldBeNull();
        others!.Details.ShouldHaveSingleItem().Path.ShouldBe("derived_from[0]");
        ReferenceVisibilityTests.Same(others, absent);
    }

    // A learning with one supporting retrospective, and two other agents each holding a retrospective to link.
    private static async Task<(QxId LearningId, (QxId Agent, QxId Retro) First, (QxId Agent, QxId Retro) Second)> LearningWithTwoLinkersAsync(TestHost host)
    {
        (QxId proposer, Thesis proposerThesis) = await PublishOwedThesisAsync(host);
        QxId proposerRetro = (await host.SendAsync(Retro(proposer, proposerThesis))).Value.Node.Id;
        QxId learningId = (await host.SendAsync(Learning(proposer, StrategyParameter.RequiredReturn, 0.01m, LearningDirection.Conservative, proposerRetro))).Value.Node.Id;
        (QxId firstAgent, Thesis firstThesis) = await PublishOwedThesisAsync(host);
        QxId firstRetro = (await host.SendAsync(Retro(firstAgent, firstThesis))).Value.Node.Id;
        (QxId secondAgent, Thesis secondThesis) = await PublishOwedThesisAsync(host);
        QxId secondRetro = (await host.SendAsync(Retro(secondAgent, secondThesis))).Value.Node.Id;
        return (learningId, (firstAgent, firstRetro), (secondAgent, secondRetro));
    }

    internal static async Task<(QxId AgentId, Thesis Thesis)> PublishOwedThesisAsync(TestHost host)
    {
        (QxId agentId, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(agentId, ownerId);
        WriteReceipt receipt = (await host.SendAsync(new PublishThesis(agentId, TestHost.Ko, host.Thesis(strategy) with
        {
            Context = Context.Any.With(ContextDimension.Sector, "consumer_staples"),
        }))).Value;
        Thesis thesis = (await host.Theses.GetAsync(receipt.Node.Id, 1, TestContext.Current.CancellationToken))!;
        host.Time.Advance(TimeSpan.FromDays(31));
        host.Theses.Owed.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt));
        return (agentId, thesis);
    }

    internal static PostRetrospective Retro(QxId agentId, Thesis thesis) =>
        new(
            agentId,
            thesis.Ref,
            [.. thesis.Claims.Select(c => c.Id)],
            [new AttributionShare("volume", new Share(6_000))],
            Quality.Good,
            Quality.Mixed,
            [BiasCheck.Hindsight],
            "Volume recovered later than assumed; the margin call was right for the wrong reason.",
            [],
            []);

    private static ProposeLearning Learning(QxId agentId, StrategyParameter parameter, decimal delta, LearningDirection direction, QxId derivedFrom) =>
        new(
            agentId,
            Context.Any.With(ContextDimension.Sector, "consumer_staples"),
            "Bottlers after a volume miss",
            new ParameterAdjustment(parameter, MetricValue.FromDecimal(delta)),
            direction,
            ImmutableArray.Create(derivedFrom));
}
