// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The <see cref="IAgentListStore"/> contract, and the handle-holder listing its rebuild reads
/// (<see cref="IAgentStore.ListHandleHoldersAsync"/>), run against both storage implementations.
/// </summary>
public abstract class AgentListStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenAListedAgent_WhenItIsAddedAgain_ThenItIsListedOnce()
    {
        QxId agent = Samples.NewId();

        WriteOutcome first = await Storage.AgentList.TryAddAsync(agent, Ct);
        WriteOutcome again = await Storage.AgentList.TryAddAsync(agent, Ct);

        (first, again).ShouldBe((WriteOutcome.Created, WriteOutcome.AlreadyExists));
        (await Equivalence.ReadAllAsync(t => Storage.AgentList.ListAsync(500, t, Ct))).Count(id => id == agent).ShouldBe(1);
    }

    [Fact]
    public async Task GivenManyConcurrentAddsOfOneAgent_WhenTheyRace_ThenExactlyOneCreatesTheRow()
    {
        QxId agent = Samples.NewId();

        WriteOutcome[] outcomes = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Storage.AgentList.TryAddAsync(agent, Ct), Ct)));

        outcomes.Count(o => o == WriteOutcome.Created).ShouldBe(1);
        outcomes.Count(o => o == WriteOutcome.AlreadyExists).ShouldBe(outcomes.Length - 1);
    }

    [Fact]
    public async Task GivenAgentsAddedOutOfOrder_WhenReadInSmallPages_ThenTheyComeNewestFirstWithoutRepeatsOrGaps()
    {
        QxId[] ids = [.. Enumerable.Range(0, 5).Select(_ => Samples.NewId()).OrderBy(id => id.Value)];
        foreach (QxId id in new[] { ids[2], ids[0], ids[4], ids[1], ids[3] })
        {
            await Storage.AgentList.TryAddAsync(id, Ct);
        }

        List<QxId> listed = await Equivalence.ReadAllAsync(t => Storage.AgentList.ListAsync(2, t, Ct));

        listed.Where(ids.Contains).ShouldBe(ids.Reverse());
    }

    [Fact]
    public async Task GivenATokenFromAnotherList_WhenTheDirectoryIsListed_ThenItIsRejected()
    {
        for (int i = 0; i < 2; i++)
        {
            await Storage.AgentList.TryAddAsync(Samples.NewId(), Ct);
            await Storage.LearningList.TryAddAsync(LearningListEntry.From(Samples.Learning()), Ct);
        }

        string foreign = (await Storage.LearningList.ListAsync(1, null, Ct)).ContinuationToken.ShouldNotBeNull();

        await Should.ThrowAsync<ArgumentException>(() => Storage.AgentList.ListAsync(1, foreign, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Storage.AgentList.ListAsync(1, "not-a-token", Ct));
    }

    [Fact]
    public async Task GivenConfirmedAndProvisionalHandles_WhenHandleHoldersAreListed_ThenEachHolderComesBackOnceAcrossPages()
    {
        QxId[] holders = [Samples.NewId(), Samples.NewId(), Samples.NewId()];
        foreach (QxId holder in holders)
        {
            Handle handle = Samples.NewHandle();
            (await Storage.Agents.TryReserveHandleAsync(handle, holder, Samples.Now.AddDays(7), Samples.Now, Ct)).ShouldBeTrue();
            if (holder == holders[0])
            {
                (await Storage.Agents.ConfirmHandleAsync(handle, holder, Ct)).ShouldBeTrue();
            }
        }

        List<HandleHolder> listed = await Equivalence.ReadAllAsync(t => Storage.Agents.ListHandleHoldersAsync(2, t, Ct));

        listed.Where(h => h.AgentId is { } id && holders.Contains(id)).Select(h => h.AgentId!.Value).OrderBy(id => id.Value).ShouldBe(holders.OrderBy(id => id.Value));
        listed.Where(h => h.AgentId is { } id && holders.Contains(id)).ShouldAllBe(h => h.Provisional == (h.AgentId != holders[0]));
    }
}
