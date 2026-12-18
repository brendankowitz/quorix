// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>Creates new <see cref="QxId"/> values.</summary>
public interface IQxIdGenerator
{
    /// <summary>
    /// Returns a new ID. Within one generator, every ID is strictly greater than the previous one,
    /// even if the clock stands still or moves backwards. Safe to call from many threads.
    /// </summary>
    QxId NewId();
}
