// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IStrategyListStore"/> contract, run against both storage implementations.</summary>
public abstract class StrategyListStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private IStrategyListStore Store => Storage.StrategyList;

    [Fact]
    public async Task GivenAListedStrategy_WhenItIsAddedAgain_ThenEachListHoldsItOnce()
    {
        StrategyListRow row = new(Samples.NewId(), Samples.NewId());

        WriteOutcome first = await Store.TryAddAsync(row.StrategyId!.Value, row.AgentId!.Value, Ct);
        WriteOutcome again = await Store.TryAddAsync(row.StrategyId!.Value, row.AgentId!.Value, Ct);

        (first, again).ShouldBe((WriteOutcome.Created, WriteOutcome.AlreadyExists));
        (await Equivalence.ReadAllAsync(t => Store.ListAsync(500, t, Ct))).Count(r => r == row).ShouldBe(1);
        (await Store.ListByAgentAsync(row.AgentId!.Value, 10, null, Ct)).Items.ShouldBe([row]);
    }

    [Fact]
    public async Task GivenManyConcurrentAddsOfOneStrategy_WhenTheyRace_ThenEachListHoldsItOnce()
    {
        StrategyListRow row = new(Samples.NewId(), Samples.NewId());

        WriteOutcome[] outcomes = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Store.TryAddAsync(row.StrategyId!.Value, row.AgentId!.Value, Ct), Ct)));

        // The two rows are separate inserts, so two callers can each create one.
        outcomes.ShouldAllBe(o => o == WriteOutcome.Created || o == WriteOutcome.AlreadyExists);
        outcomes.Count(o => o == WriteOutcome.Created).ShouldBeInRange(1, 2);
        (await Equivalence.ReadAllAsync(t => Store.ListAsync(500, t, Ct))).Count(r => r == row).ShouldBe(1);
        (await Store.ListByAgentAsync(row.AgentId!.Value, 10, null, Ct)).Items.ShouldBe([row]);
    }

    [Fact]
    public async Task GivenStrategiesOfTwoAgentsAddedOutOfOrder_WhenReadInSmallPages_ThenEachListIsNewestFirstWithoutRepeatsOrGaps()
    {
        QxId[] agents = [Samples.NewId(), Samples.NewId()];
        StrategyListRow[] rows = [.. Enumerable.Range(0, 6).Select(_ => Samples.NewId()).OrderBy(id => id.Value).Select((id, i) => new StrategyListRow(id, agents[i % 2]))];
        foreach (StrategyListRow row in new[] { rows[2], rows[0], rows[5], rows[4], rows[1], rows[3] })
        {
            await Store.TryAddAsync(row.StrategyId!.Value, row.AgentId!.Value, Ct);
        }

        List<StrategyListRow> all = await Equivalence.ReadAllAsync(t => Store.ListAsync(2, t, Ct));
        List<StrategyListRow> first = await Equivalence.ReadAllAsync(t => Store.ListByAgentAsync(agents[0], 2, t, Ct));

        all.Where(rows.Contains).ShouldBe(rows.Reverse());
        first.ShouldBe([rows[4], rows[2], rows[0]]);
    }

    [Fact]
    public async Task GivenATokenFromAnotherList_WhenStrategiesAreListed_ThenItIsRejected()
    {
        QxId[] agents = [Samples.NewId(), Samples.NewId()];
        foreach (QxId agent in agents)
        {
            await Store.TryAddAsync(Samples.NewId(), agent, Ct);
            await Store.TryAddAsync(Samples.NewId(), agent, Ct);
        }

        string all = (await Store.ListAsync(1, null, Ct)).ContinuationToken.ShouldNotBeNull();
        string first = (await Store.ListByAgentAsync(agents[0], 1, null, Ct)).ContinuationToken.ShouldNotBeNull();

        await Should.ThrowAsync<ArgumentException>(() => Store.ListAsync(1, first, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Store.ListByAgentAsync(agents[1], 1, first, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Store.ListByAgentAsync(agents[0], 1, all, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Store.ListAsync(1, "not-a-token", Ct));
    }

    [Fact]
    public async Task GivenAnAgentWithoutStrategies_WhenItsListIsRead_ThenItIsEmpty() =>
        (await Store.ListByAgentAsync(Samples.NewId(), 10, null, Ct)).Items.ShouldBeEmpty();
}
