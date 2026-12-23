// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IStrategyStore"/> contract.</summary>
public abstract class StrategyStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private IStrategyStore Store => Storage.Strategies;

    [Fact]
    public async Task GivenStrategy_WhenPublishedAndRevised_ThenEachVersionRoundTripsAndLatestIsTheRevision()
    {
        // Arrange
        Strategy v1 = Samples.Strategy();
        Strategy v2 = v1.Revise(s => s with { Summary = "Tighter payout gate.", ForkOf = null, BecauseOf = [] }, Samples.Now.AddDays(1));

        // Act
        WriteOutcome first = await Store.PublishAsync(v1, Samples.Hash("v1"), Ct);
        WriteOutcome second = await Store.PublishAsync(v2, Samples.Hash("v2"), Ct);
        (await Store.GetHashAsync(v1.Id, 1, Ct)).ShouldBe(Samples.Hash("v1"));
        (await Store.GetHashAsync(v1.Id, null, Ct)).ShouldBe(Samples.Hash("v2"));
        (await Store.GetHashAsync(v1.Id, 3, Ct)).ShouldBeNull();

        // Assert
        first.ShouldBe(WriteOutcome.Created);
        second.ShouldBe(WriteOutcome.Created);
        (await Store.GetAsync(v1.Id, 1, Ct)).ShouldBeEquivalentJson<Strategy?>(v1);
        (await Store.GetAsync(v1.Id, null, Ct)).ShouldBeEquivalentJson<Strategy?>(v2);
        (await Store.GetAsync(Samples.NewId(), null, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenPublishedVersion_WhenReplayedOrChanged_ThenReplayIsAlreadyExistsAndChangeIsConflict()
    {
        // Arrange
        Strategy strategy = Samples.Strategy();
        await Store.PublishAsync(strategy, Samples.Hash("v1"), Ct);

        // Act
        WriteOutcome replay = await Store.PublishAsync(strategy, Samples.Hash("v1"), Ct);
        WriteOutcome changed = await Store.PublishAsync(strategy with { Name = "Other" }, Samples.Hash("v1b"), Ct);

        // Assert
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        (await Store.GetAsync(strategy.Id, null, Ct))!.Name.ShouldBe(strategy.Name);
    }

    [Fact]
    public async Task GivenStrategiesWithSeveralVersionsAndAScorecard_WhenIdsAreListedInSmallPages_ThenEachComesBackOnce()
    {
        // Arrange
        Strategy revised = Samples.Strategy();
        Strategy single = Samples.Strategy();
        await Store.PublishAsync(revised, Samples.Hash("v1"), Ct);
        await Store.PublishAsync(revised.Revise(s => s with { ForkOf = null, BecauseOf = [] }, Samples.Now.AddDays(1)), Samples.Hash("v2"), Ct);
        await Store.SaveScorecardAsync(Samples.Scorecard(revised.Id, revised.Context, 0.2), null, Ct);
        await Store.PublishAsync(single, Samples.Hash("v1"), Ct);

        // Act
        List<QxId> listed = await Equivalence.ReadAllAsync(t => Store.ListStrategyIdsAsync(2, t, Ct));

        // Assert
        listed.Count(id => id == revised.Id).ShouldBe(1);
        listed.Count(id => id == single.Id).ShouldBe(1);
        await Should.ThrowAsync<ArgumentException>(() => Store.ListStrategyIdsAsync(1, "not-a-token", Ct));
    }

    [Fact]
    public async Task GivenScorecard_WhenSavedWithAndWithoutTokens_ThenOnlyMatchingTokensWrite()
    {
        // Arrange
        StrategyScorecard card = Samples.Scorecard(Samples.NewId(), Samples.ContextWith(Samples.NewTag()), 0.2);

        // Act
        ConditionalWriteResult replaceMissing = await Store.SaveScorecardAsync(card, new VersionToken("stale"), Ct);
        ConditionalWriteResult inserted = await Store.SaveScorecardAsync(card, null, Ct);
        ConditionalWriteResult insertedAgain = await Store.SaveScorecardAsync(card, null, Ct);
        ConditionalWriteResult replaced = await Store.SaveScorecardAsync(card with { Theses = 9 }, inserted.Version, Ct);
        ConditionalWriteResult stale = await Store.SaveScorecardAsync(card with { Theses = 1 }, inserted.Version, Ct);

        // Assert
        replaceMissing.Status.ShouldBe(ConditionalWriteStatus.NotFound);
        inserted.Status.ShouldBe(ConditionalWriteStatus.Updated);
        insertedAgain.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        replaced.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        Versioned<StrategyScorecard>? stored = await Store.GetScorecardAsync(card.StrategyId, card.Context.Hash, Ct);
        stored!.Version.ShouldBe(replaced.Version!.Value);
        stored.Value.ShouldBeEquivalentJson(card with { Theses = 9 });
    }

    [Fact]
    public async Task GivenScorecardsUnderATag_WhenListedByContext_ThenBestComesFirstAndAMovedScorecardAppearsOnce()
    {
        // Arrange
        string tag = Samples.NewTag();
        Context context = Samples.ContextWith(tag);
        StrategyScorecard low = Samples.Scorecard(Samples.NewId(), context, -0.2);
        StrategyScorecard mid = Samples.Scorecard(Samples.NewId(), context, 0.1);
        StrategyScorecard high = Samples.Scorecard(Samples.NewId(), context, 0.5);
        ConditionalWriteResult midWrite = default!;
        foreach (StrategyScorecard card in new[] { low, mid, high })
        {
            ConditionalWriteResult result = await Store.SaveScorecardAsync(card, null, Ct);
            if (card == mid)
            {
                midWrite = result;
            }
        }

        await Store.SaveScorecardAsync(Samples.Scorecard(Samples.NewId(), Samples.ContextWith(Samples.NewTag()), 0.9), null, Ct);

        // Act
        List<StrategyScorecard> before = await Equivalence.ReadAllAsync(t => Store.ListByContextAsync(ContextDimension.Sector, tag, 1, t, Ct));
        await Store.SaveScorecardAsync(mid with { MeanPeerScore = 0.9 }, midWrite.Version, Ct);
        List<StrategyScorecard> after = await Equivalence.ReadAllAsync(t => Store.ListByContextAsync(ContextDimension.Sector, tag, 2, t, Ct));
        List<StrategyScorecard> byMarket = await Equivalence.ReadAllAsync(t => Store.ListByContextAsync(ContextDimension.Market, "US", 50, t, Ct));

        // Assert
        before.Select(s => s.StrategyId).ShouldBe([high.StrategyId, mid.StrategyId, low.StrategyId]);
        after.Select(s => s.StrategyId).ShouldBe([mid.StrategyId, high.StrategyId, low.StrategyId]);
        after[0].MeanPeerScore.ShouldBe(0.9);
        byMarket.Select(s => s.StrategyId).ShouldContain(low.StrategyId);
    }
}
