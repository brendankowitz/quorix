// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The queue of accepted writes that projection, transparency-log and scheduling workers consume.</summary>
public interface IAcceptedQueue : IWorkQueue<AcceptedWrite>;
