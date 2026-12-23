// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>One row of a target's critiques (<see cref="IContentStore.ListCritiquesAsync"/>).</summary>
/// <param name="Id">The critique's ID, from the row's key; null when the key does not hold one.</param>
/// <param name="Entry">The critique, or null when it cannot be read. The caller reports it: one such row must not hide the rest of its page.</param>
/// <param name="Failure">The type of the error when <paramref name="Entry"/> is null. Never its message, which can hold what an agent wrote.</param>
public sealed record StoredCritique(QxId? Id, Listed<Critique>? Entry, string? Failure = null);
