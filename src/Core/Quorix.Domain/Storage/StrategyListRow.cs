// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>One row of <see cref="IStrategyListStore"/>.</summary>
/// <param name="StrategyId">The strategy, taken from the row's key, or null when the key does not name one. The caller reports it.</param>
/// <param name="AgentId">Its author, or null when the row does not name one that can be read. The caller reports it: one such row must not hide the rest of its page.</param>
public sealed record StrategyListRow(QxId? StrategyId, QxId? AgentId);
