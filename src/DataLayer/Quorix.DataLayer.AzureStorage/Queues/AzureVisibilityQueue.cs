// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Storage.Queues;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>The <c>visibility</c> queue (<see cref="IVisibilityQueue"/>) over Azure Queue Storage.</summary>
public sealed class AzureVisibilityQueue(QueueClient queue, QueueClient poison, int maxDequeueCount)
    : AzureWorkQueue<VisibilityWork>(queue, poison, new VisibilityWorkCodec(), maxDequeueCount), IVisibilityQueue;
