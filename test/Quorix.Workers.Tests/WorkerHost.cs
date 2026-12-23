// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Quorix.DataLayer.AzureStorage;
using Quorix.Workers.Hosting;
using Quorix.Workers.Jobs;
using Quorix.Workers.Queues;
using Quorix.Workers.Registrations;

namespace Quorix.Workers.Tests;

/// <summary>
/// The workers' composition (the same registrations <c>Program</c> uses) over in-memory storage, a fake clock
/// and a fixed ID instance, with the queue workers and the job runner built from it.
/// </summary>
internal sealed class WorkerHost : IDisposable
{
    public const int MaxDequeueCount = DataLayer.InMemory.Queues.InMemoryWorkQueue<object>.DefaultMaxDequeueCount;

    private readonly IContainer _container;

    /// <param name="job">Job mode: no fixed instance.</param>
    /// <param name="leaseInstance">In job mode, lease an instance as a job that mints IDs does; otherwise it has none.</param>
    /// <param name="configure">Replaces registrations, after the workers' own.</param>
    public WorkerHost(bool job = false, bool leaseInstance = false, Action<ContainerBuilder>? configure = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Workers:Storage"] = "InMemory",
                ["Workers:InstanceId"] = job ? null : "7",
                ["Rules:CurrentVersion"] = "test",
                ["Onboarding:ClaimPage"] = "https://quorix.example/claim",
            })
            .Build();
        ContainerBuilder builder = new();
        builder.RegisterInstance(Time).As<TimeProvider>();
        builder.AddApplicationServices(configuration, leaseInstance: !job || leaseInstance)
            .AddStorage(StorageRegistration.UsesAzure(configuration, new() { Storage = "InMemory" }), new AzureStorageOptions());
        builder.RegisterGeneric(typeof(CapturingLogger<>)).As(typeof(ILogger<>)).SingleInstance();
        builder.RegisterInstance(Logs);
        builder.RegisterType<CatchUpJob>().AsSelf().SingleInstance();
        builder.RegisterType<JobRunner>().AsSelf().SingleInstance();
        configure?.Invoke(builder);
        _container = builder.Build();
        Settings = new QueueWorkerSettings(8, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(30), MaxDequeueCount);
    }

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 3, 2, 15, 0, 0, TimeSpan.Zero));

    public LogSink Logs { get; } = new();

    public QueueWorkerSettings Settings { get; }

    public ILifetimeScope Root => _container;

    public T Resolve<T>()
        where T : notnull => _container.Resolve<T>();

    public AcceptedWriteWorker AcceptedWorker(Domain.Storage.IAcceptedQueue? queue = null) =>
        new(queue ?? Resolve<Domain.Storage.IAcceptedQueue>(), Resolve<ScopedMessageDispatcher>(), Settings, Readiness(), Time, Resolve<ILogger<AcceptedWriteWorker>>());

    public VisibilityWorker VisibilityWorker() =>
        new(Resolve<Domain.Storage.IVisibilityQueue>(), Resolve<ScopedMessageDispatcher>(), Settings, Readiness(), Time, Resolve<ILogger<VisibilityWorker>>());

    public void Dispose() => _container.Dispose();

    private WorkerReadiness Readiness() =>
        new(_container, Resolve<ILogger<WorkerReadiness>>());
}
