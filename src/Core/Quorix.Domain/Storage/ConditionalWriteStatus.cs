// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Outcome of an ETag-conditional update.</summary>
public enum ConditionalWriteStatus
{
    Updated = 1,
    PreconditionFailed = 2,
    NotFound = 3,
}
