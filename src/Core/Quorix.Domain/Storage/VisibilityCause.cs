// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The enforcement action a visibility recompute is owed for: a ban, or the appeal decision that overturned one.
/// <paramref name="Subject"/> is the agent or owner whose enforcement history records it.
/// </summary>
public sealed record VisibilityCause(NodeRef Subject, QxId ActionId);
