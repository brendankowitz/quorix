// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Queues;

/// <summary>In-memory <see cref="IVisibilityQueue"/>.</summary>
public sealed class InMemoryVisibilityQueue(TimeProvider timeProvider, int maxDequeueCount = InMemoryWorkQueue<VisibilityWork>.DefaultMaxDequeueCount)
    : InMemoryWorkQueue<VisibilityWork>(timeProvider, maxDequeueCount), IVisibilityQueue;
