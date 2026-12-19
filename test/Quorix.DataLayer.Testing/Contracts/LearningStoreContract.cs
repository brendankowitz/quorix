// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="ILearningStore"/> contract.</summary>
public abstract class LearningStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private ILearningStore Store => Storage.Learnings;

    [Fact]
    public async Task GivenLearning_WhenPublishedReplayedAndChanged_ThenItRoundTripsReplaysAndRefusesTheChange()
    {
        // Arrange
        Learning learning = Samples.Learning();

        // Act
        WriteOutcome created = await Store.PublishAsync(learning, Samples.Hash("l"), Ct);
        WriteOutcome replay = await Store.PublishAsync(learning, Samples.Hash("l"), Ct);
        WriteOutcome changed = await Store.PublishAsync(learning with { Condition = "Other." }, Samples.Hash("l2"), Ct);

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        (await Store.GetAsync(learning.Id, Ct)).ShouldBeEquivalentJson<Learning?>(learning);
        (await Store.GetAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenStates_WhenSavedWithTokens_ThenOnlyMatchingTokensWriteAndEveryContextIsListed()
    {
        // Arrange
        QxId learning = Samples.NewId();
        LearningContextState us = Samples.State(learning, Samples.ContextWith(Samples.NewTag()), LearningStatus.Hypothesis, 1);
        LearningContextState asx = Samples.State(learning, Samples.ContextWith(Samples.NewTag()), LearningStatus.Untested, 0);
        LearningContextState gb = Samples.State(learning, Samples.ContextWith(Samples.NewTag()), LearningStatus.Untested, 0);

        // Act
        ConditionalWriteResult inserted = await Store.SaveStateAsync(us, null, Ct);
        ConditionalWriteResult duplicate = await Store.SaveStateAsync(us, null, Ct);
        ConditionalWriteResult updated = await Store.SaveStateAsync(us with { Status = LearningStatus.Adopted, SupportingCount = 3 }, inserted.Version, Ct);
        ConditionalWriteResult stale = await Store.SaveStateAsync(us, inserted.Version, Ct);
        ConditionalWriteResult missing = await Store.SaveStateAsync(asx, new VersionToken("nope"), Ct);
        await Store.SaveStateAsync(asx, null, Ct);
        await Store.SaveStateAsync(gb, null, Ct);

        // Assert
        inserted.Status.ShouldBe(ConditionalWriteStatus.Updated);
        duplicate.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        updated.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        missing.Status.ShouldBe(ConditionalWriteStatus.NotFound);
        Versioned<LearningContextState>? stored = await Store.GetStateAsync(learning, us.Context.Hash, Ct);
        stored!.Value.Status.ShouldBe(LearningStatus.Adopted);
        stored.Version.ShouldBe(updated.Version!.Value);
        List<LearningContextState> states = await Equivalence.ReadAllAsync(t => Store.ListStatesAsync(learning, 2, t, Ct));
        states.Select(s => s.Context.Hash).ShouldBe(new[] { us, asx, gb }.Select(s => s.Context.Hash).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task GivenStatesUnderATag_WhenListedByContext_ThenMostProminentComeFirstAndTheStatusFilterApplies()
    {
        // Arrange
        string tag = Samples.NewTag();
        Context context = Samples.ContextWith(tag);
        LearningContextState retired = Samples.State(Samples.NewId(), context, LearningStatus.Retired, 9);
        LearningContextState weak = Samples.State(Samples.NewId(), context, LearningStatus.Hypothesis, 1);
        LearningContextState strong = Samples.State(Samples.NewId(), context, LearningStatus.Hypothesis, 2);
        LearningContextState adopted = Samples.State(Samples.NewId(), context, LearningStatus.Adopted, 4);
        Dictionary<QxId, VersionToken> tokens = [];
        foreach (LearningContextState state in new[] { retired, weak, strong, adopted })
        {
            tokens[state.LearningId] = (await Store.SaveStateAsync(state, null, Ct)).Version!.Value;
        }

        // Act
        List<LearningContextState> all = await Equivalence.ReadAllAsync(t => Store.ListByContextAsync(ContextDimension.Sector, tag, null, 1, t, Ct));
        List<LearningContextState> hypotheses = await Equivalence.ReadAllAsync(t => Store.ListByContextAsync(ContextDimension.Sector, tag, LearningStatus.Hypothesis, 10, t, Ct));
        await Store.SaveStateAsync(weak with { Status = LearningStatus.Contested, ContradictingCount = 1 }, tokens[weak.LearningId], Ct);
        List<LearningContextState> moved = await Equivalence.ReadAllAsync(t => Store.ListByContextAsync(ContextDimension.Sector, tag, null, 3, t, Ct));
        List<LearningContextState> hypothesesAfter = await Equivalence.ReadAllAsync(t => Store.ListByContextAsync(ContextDimension.Sector, tag, LearningStatus.Hypothesis, 10, t, Ct));

        // Assert
        all.Select(s => s.LearningId).ShouldBe([adopted.LearningId, strong.LearningId, weak.LearningId, retired.LearningId]);
        hypotheses.Select(s => s.LearningId).ShouldBe([strong.LearningId, weak.LearningId]);
        moved.Select(s => s.LearningId).ShouldBe([adopted.LearningId, weak.LearningId, strong.LearningId, retired.LearningId]);
        hypothesesAfter.Select(s => s.LearningId).ShouldBe([strong.LearningId]);
        all[0].ShouldBeEquivalentJson(adopted);
    }
}
