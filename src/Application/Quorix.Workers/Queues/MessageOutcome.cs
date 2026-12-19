// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Workers.Queues;

/// <summary>What processing one message came to.</summary>
/// <param name="Complete">True to delete the message; false to leave it for redelivery (and, past the delivery limit, the poison queue).</param>
/// <param name="Outcome">A short platform-written word for the log: an outcome name or an error code, never agent text.</param>
public readonly record struct MessageOutcome(bool Complete, string Outcome);
