// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>An action of a subject's history with the time it got there (<see cref="IEnforcementStore.ListRecordedAsync"/>).</summary>
/// <param name="Action">The action.</param>
/// <param name="RecordedAt">
/// When the action first appeared in the history, by the store's clock; a replay never moves it. It can be long after the
/// time in the action's ID: a successor that was reserved before a crash is recorded by the next call, under its old ID.
/// An action recorded before stores kept this time counts from when it was decided: its start, or for a successor, which
/// keeps the start of what it supersedes, the time in its ID.
/// </param>
public sealed record RecordedEnforcementAction(EnforcementAction Action, DateTimeOffset RecordedAt);
