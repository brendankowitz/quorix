// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.Metrics;

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>Metrics of the work queues (meter <c>Quorix.DataLayer.AzureStorage.Queues</c>).</summary>
public static class QueueMetrics
{
    /// <summary>The meter name to subscribe to (for example in OpenTelemetry's <c>AddMeter</c>).</summary>
    public const string MeterName = "Quorix.DataLayer.AzureStorage.Queues";

    private static readonly Meter Meter = new(MeterName);

    /// <summary>Messages moved to a poison queue, tagged with <c>queue</c> and <c>reason</c>.</summary>
    public static readonly Counter<long> Poisoned = Meter.CreateCounter<long>("quorix.queue.poisoned", description: "Messages moved to a poison queue.");

    /// <summary>Failed poison moves (the message stays and is retried), tagged with <c>queue</c>, <c>reason</c> and <c>status</c>.</summary>
    public static readonly Counter<long> PoisonMoveFailures = Meter.CreateCounter<long>("quorix.queue.poison_move_failures", description: "Poison moves that failed; the message stays on its queue.");
}
