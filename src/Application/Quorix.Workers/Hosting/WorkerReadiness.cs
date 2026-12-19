// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Infrastructure;
using Quorix.DataLayer.AzureStorage;

namespace Quorix.Workers.Hosting;

/// <summary>
/// Creates the Azure tables, container and queues in the background, retrying with backoff (resolving the
/// clients inside the loop, so a configuration error is logged and retried rather than crashing the host),
/// then leases an ID-generator instance as the API does. The queue workers wait on <see cref="WaitAsync"/>
/// before they receive anything.
/// </summary>
/// <remarks>
/// The lease outlives the host's stop: messages still in flight when the host stops may mint IDs, so it is
/// released only at <see cref="IHostApplicationLifetime.ApplicationStopped"/>, after every worker has stopped,
/// waiting at most <see cref="ReleaseWait"/>.
/// </remarks>
public sealed partial class WorkerReadiness(ILifetimeScope scope, IHostApplicationLifetime lifetime, ILogger<WorkerReadiness> logger) : BackgroundService
{
    /// <summary>The longest shutdown waits for the lease release to reach storage.</summary>
    public static readonly TimeSpan ReleaseWait = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan LeasePoll = TimeSpan.FromSeconds(1);

    private readonly TaskCompletionSource _storage = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stopLease = new();
    private Task _lease = Task.CompletedTask;

    /// <summary>Completes once storage is initialized and, when the host leases one, an ID instance is held.</summary>
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await _storage.Task.WaitAsync(cancellationToken);
        if (scope.TryResolve(out InstanceSlotLeaser? leaser))
        {
            while (!leaser.IsHolding)
            {
                await Task.Delay(LeasePoll, cancellationToken);
            }
        }
    }

    public override void Dispose()
    {
        _stopLease.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await InitializeStorageAsync(stoppingToken);
        if (_storage.Task.IsCompleted && scope.TryResolve(out InstanceSlotLeaser? leaser))
        {
            _lease = leaser.RunAsync(_stopLease.Token);
            lifetime.ApplicationStopped.Register(ReleaseAfterDrain);
        }
    }

    private async Task InitializeStorageAsync(CancellationToken stoppingToken)
    {
        if (!scope.IsRegistered<AzureStorageInitializer>())
        {
            _storage.TrySetResult();
            return;
        }

        TimeSpan delay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await scope.Resolve<AzureStorageInitializer>().InitializeAsync(stoppingToken);
                _storage.TrySetResult();
                LogStorageReady(logger);
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogStorageFailed(logger, delay, exception);
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
        }
    }

    // ApplicationStopped callbacks are synchronous; the bounded wait lets the release finish before exit.
    private void ReleaseAfterDrain()
    {
        _stopLease.Cancel();
        _lease.Wait(ReleaseWait);
    }

    [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = "Storage initialized.")]
    private static partial void LogStorageReady(ILogger logger);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Error, Message = "Storage initialization failed; retrying in {Delay}.")]
    private static partial void LogStorageFailed(ILogger logger, TimeSpan delay, Exception exception);
}
