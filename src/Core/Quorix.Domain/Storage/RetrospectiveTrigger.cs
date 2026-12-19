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
public sealed record RetrospectiveTrigger(VersionRef Thesis, RetroTrigger Trigger, DateTimeOffset At, DateTimeOffset VisibleAt);
