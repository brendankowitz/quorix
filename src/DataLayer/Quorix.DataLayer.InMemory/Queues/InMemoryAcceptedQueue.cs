// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Queues;

/// <summary>In-memory <see cref="IAcceptedQueue"/>.</summary>
public sealed class InMemoryAcceptedQueue(TimeProvider timeProvider, int maxDequeueCount = InMemoryWorkQueue<AcceptedWrite>.DefaultMaxDequeueCount)
    : InMemoryWorkQueue<AcceptedWrite>(timeProvider, maxDequeueCount), IAcceptedQueue;
