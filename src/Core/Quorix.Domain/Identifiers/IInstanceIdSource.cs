// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>Where a <see cref="QxIdGenerator"/> gets its instance number at the moment it mints an ID.</summary>
public interface IInstanceIdSource
{
    /// <summary>
    /// The instance this process may stamp on an ID minted for the millisecond <paramref name="at"/>; false
    /// when it holds none covering that time, and then it must not mint. The generator passes the ID's own
    /// timestamp, read before asking, so a process that stalls after the check still mints only inside the
    /// lease it checked.
    /// </summary>
    bool TryGetInstance(DateTimeOffset at, out int instance);
}
