// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// The queue of visibility recomputes that agent and owner bans, and their overturns, start: the
/// <c>visibility</c> queue, drained by the workers. Delivery is at least once and in no set order, so each
/// step recomputes from the current standing rather than from what the message says changed.
/// </summary>
public interface IVisibilityQueue : IWorkQueue<VisibilityWork>;
