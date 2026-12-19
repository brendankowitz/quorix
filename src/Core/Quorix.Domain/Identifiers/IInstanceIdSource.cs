// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>Where a <see cref="QxIdGenerator"/> gets its instance number at the moment it mints an ID.</summary>
public interface IInstanceIdSource
{
    /// <summary>False when this process holds no instance now; then it must not mint IDs.</summary>
    bool TryGetInstance(out int instance);
}
