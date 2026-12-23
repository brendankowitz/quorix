// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Tests;

public sealed class InMemoryStorageModuleTests
{
    [Fact]
    public void GivenTheModule_WhenEveryStorageInterfaceIsResolved_ThenEachHasOneSharedInstance()
    {
        // Arrange
        ContainerBuilder builder = new();
        builder.RegisterModule<InMemoryStorageModule>();
        using IContainer container = builder.Build();

        // Act
        Type[] interfaces =
        [
            typeof(IAgentStore), typeof(IOwnerStore), typeof(IThesisStore), typeof(IStrategyStore), typeof(ILearningStore),
            typeof(IContentStore), typeof(IEdgeStore), typeof(IVoteStore), typeof(IEndorsementStore), typeof(IDueClaimStore),
            typeof(IEnforcementStore), typeof(IQuotaStore), typeof(ITransparencyLog), typeof(IAcceptedQueue),
            typeof(IAgentClaimStore), typeof(IRulesAcknowledgementStore), typeof(IReportStore), typeof(IInstrumentStore), typeof(IReportedPriceStore),
        ];

        // Assert
        foreach (Type type in interfaces)
        {
            container.Resolve(type).ShouldBeSameAs(container.Resolve(type));
        }

        container.Resolve<IAcceptedQueue>().ShouldBeSameAs(container.Resolve<InMemoryAcceptedQueue>());
    }

    [Fact]
    public async Task GivenStoresFromTheModule_WhenOneWritesAndAnotherReads_ThenTheyShareOneDatabase()
    {
        // Arrange
        ContainerBuilder builder = new();
        builder.RegisterModule<InMemoryStorageModule>();
        using IContainer container = builder.Build();
        Owner owner = Samples.Owner();
        Agent agent = Samples.Agent(Samples.NewHandle(), ownerId: owner.Id);
        IAgentStore agents = container.Resolve<IAgentStore>();

        // Act
        await agents.TryReserveHandleAsync(agent.Handle, agent.Id, Samples.Now.AddDays(7), Samples.Now, TestContext.Current.CancellationToken);
        await agents.CreateAsync(agent, TestContext.Current.CancellationToken);
        Page<QxId> owned = await container.Resolve<IOwnerStore>().ListAgentsAsync(owner.Id, 10, null, TestContext.Current.CancellationToken);

        // Assert
        owned.Items.ShouldBe([agent.Id]);
    }

    [Fact]
    public async Task GivenATokenThisStoreDidNotIssue_WhenPassedToAList_ThenItIsRefusedWithAPlainMessage()
    {
        // Arrange
        Stores.InMemoryDueClaimStore store = new(new InMemoryDatabase());

        // Act
        Func<Task> read = () => store.ListAsync("NYSE", new DateOnly(2026, 1, 2), 10, "%%not-a-token%%", TestContext.Current.CancellationToken);

        // Assert
        (await read.ShouldThrowAsync<ArgumentException>()).Message.ShouldContain("continuation token");
    }
}
