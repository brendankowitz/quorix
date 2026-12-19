// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.DataLayer.InMemory.Stores;

namespace Quorix.DataLayer.InMemory;

/// <summary>
/// Registers every Domain storage interface over one shared <see cref="InMemoryDatabase"/>, all single
/// instance, so a process without Azure Storage (tests, a quick local run) behaves like one storage account.
/// Uses a registered <see cref="TimeProvider"/> for queue visibility, or the system clock when there is none.
/// </summary>
public sealed class InMemoryStorageModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.RegisterInstance(TimeProvider.System).As<TimeProvider>().IfNotRegistered(typeof(TimeProvider));
        builder.RegisterType<InMemoryDatabase>().AsSelf().SingleInstance();

        builder.RegisterType<InMemoryAgentStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryOwnerStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryThesisStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryStrategyStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryLearningStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryContentStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryEdgeStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryVoteStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryEndorsementStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryDueClaimStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryEnforcementStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryQuotaStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryTransparencyLog>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryAgentClaimStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryRulesAcknowledgementStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryReportStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryAccessTokenStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryUseOnceStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryIdempotencyStore>().AsImplementedInterfaces().SingleInstance();
        builder.RegisterType<InMemoryNetworkSanctionStore>().AsImplementedInterfaces().SingleInstance();
        builder.Register(c => new InMemoryAcceptedQueue(c.Resolve<TimeProvider>())).AsSelf().AsImplementedInterfaces().SingleInstance();
    }
}
