// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Storage.Queues;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Queues;

/// <summary>The <c>accepted</c> queue (<see cref="IAcceptedQueue"/>) over Azure Queue Storage.</summary>
public sealed class AzureAcceptedQueue(QueueClient queue, QueueClient poison, int maxDequeueCount)
    : AzureWorkQueue<AcceptedWrite>(queue, poison, new AcceptedWriteCodec(), maxDequeueCount), IAcceptedQueue;
