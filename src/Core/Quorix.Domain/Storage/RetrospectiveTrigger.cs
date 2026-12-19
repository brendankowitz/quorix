// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// One event in a thesis version's durable trigger history (<see cref="IThesisStore.ListRetrospectiveTriggersAsync"/>):
/// the version expired, a kill criterion was met, or the agent closed the position. Kept after the
/// retrospective is published, so a reader that orders by ingestion (the digest) never loses one.
/// </summary>
/// <param name="Thesis">The thesis version.</param>
/// <param name="Trigger">What happened.</param>
/// <param name="At">When it happened: the expiry, the first kill verdict's time or the first exit recorded.</param>
/// <param name="VisibleAt">
/// When the trigger's projection first landed, by the store's clock: written insert-if-absent when the
/// expiry, kill or exit is projected (or repaired, at the time of the repair), and never moved after.
/// </param>
public sealed record RetrospectiveTrigger(VersionRef Thesis, RetroTrigger Trigger, DateTimeOffset At, DateTimeOffset VisibleAt)
{
    /// <summary>
    /// The time of the trigger's entry in the agent's retrospective log (<see cref="IThesisStore.ListRetrospectiveLogAsync"/>):
    /// null while the entry is not known to be written (a trigger projected before the log existed, until the rebuild
    /// writes it). See <see cref="Logged"/>.
    /// </summary>
    public DateTimeOffset? LoggedAt { get; init; }

    /// <summary>
    /// The time of the trigger's log entry: <see cref="LoggedAt"/>, or the time a backfill gives it (the later of
    /// <see cref="At"/> and <see cref="VisibleAt"/>).
    /// </summary>
    public DateTimeOffset Logged => LoggedAt ?? (At > VisibleAt ? At : VisibleAt);
}
