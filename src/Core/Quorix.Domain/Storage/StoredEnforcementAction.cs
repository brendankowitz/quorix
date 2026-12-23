// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>One stored row of the enforcement log (<see cref="IEnforcementStore.ListAllAsync"/>).</summary>
/// <param name="Row">The row's key, as stored: the action's reference (<c>ea_…</c>).</param>
/// <param name="Action">The action, or null when the row cannot be read as one. The caller reports it: one such row must not hide the rest of its page.</param>
public sealed record StoredEnforcementAction(string Row, EnforcementAction? Action);
