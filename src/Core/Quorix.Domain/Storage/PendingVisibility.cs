// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>An outbox obligation as stored.</summary>
/// <param name="Mark">The obligation and its current generation.</param>
/// <param name="Since">When it was last marked.</param>
/// <param name="Confirmed">
/// The cause is known to be recorded and its recorded effects finished (a walk queued it for a child, or it has
/// no cause). An unconfirmed obligation's cause may never have landed.
/// </param>
/// <param name="Attempts">Times the sweep has queued it since it was last marked.</param>
/// <param name="NextAttemptAt">The earliest time the sweep queues it again.</param>
/// <param name="Version">The row's token, for <see cref="IVisibilityOutbox.DeferAsync"/>.</param>
public sealed record PendingVisibility(VisibilityMark Mark, DateTimeOffset Since, bool Confirmed, int Attempts, DateTimeOffset NextAttemptAt, VersionToken Version);
