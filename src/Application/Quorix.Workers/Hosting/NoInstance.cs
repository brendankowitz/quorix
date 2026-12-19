// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Workers.Hosting;

/// <summary>The instance source of a job: none, ever, so a job that tried to mint an ID would fail rather than collide.</summary>
internal sealed class NoInstance : IInstanceIdSource
{
    public bool TryGetInstance(DateTimeOffset at, out int instance)
    {
        instance = -1;
        return false;
    }
}
