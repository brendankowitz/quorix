// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Autofac.Extensions.DependencyInjection;
using Quorix.DataLayer.AzureStorage;
using Quorix.DataLayer.InMemory.Queues;
using Quorix.ServiceDefaults;
using Quorix.Workers.Configuration;
using Quorix.Workers.Hosting;
using Quorix.Workers.Jobs;
using Quorix.Workers.Queues;
using Quorix.Workers.Registrations;

// Two modes, one image: without arguments the queue workers run until stopped; `job <name> [arguments]` runs one
// job and exits with its code (the Container Apps Jobs run this).
bool isJob = args is ["job", ..];
string jobName = args.ElementAtOrDefault(1) ?? string.Empty;
HostApplicationBuilder builder = Host.CreateApplicationBuilder(isJob ? [] : args);
builder.AddServiceDefaults();

WorkerOptions workers = builder.Configuration.GetSection(WorkerOptions.SectionName).Get<WorkerOptions>() ?? new WorkerOptions();
bool azure = StorageRegistration.UsesAzure(builder.Configuration, workers);
AzureStorageOptions azureOptions = StorageRegistration.AzureOptions(builder.Configuration);
builder.ConfigureContainer(new AutofacServiceProviderFactory(), container =>
{
    container
        .AddApplicationServices(builder.Configuration, leaseInstance: !isJob)
        .AddStorage(azure, azureOptions);
    container.RegisterInstance(QueueWorkerSettings.Default(azure ? azureOptions.MaxDequeueCount : InMemoryWorkQueue<object>.DefaultMaxDequeueCount));
    container.RegisterType<CatchUpJob>().AsSelf().SingleInstance();
    container.RegisterType<JobRunner>().AsSelf().SingleInstance();
});

if (!isJob)
{
    builder.Services.AddSingleton<WorkerReadiness>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkerReadiness>());
    builder.Services.AddHostedService<AcceptedWriteWorker>();
    builder.Services.AddHostedService<VisibilityWorker>();
}

using IHost host = builder.Build();
if (!isJob)
{
    await host.RunAsync();
    return 0;
}

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};
return await host.Services.GetRequiredService<JobRunner>().RunAsync(jobName, args.Skip(2).ToArray(), stop.Token);
