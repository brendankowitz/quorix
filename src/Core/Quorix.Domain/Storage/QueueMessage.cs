// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>A received queue message: its body, the receipt to complete it with, and how often it has been delivered.</summary>
public sealed record QueueMessage<T>(T Body, string Receipt, int DequeueCount);
