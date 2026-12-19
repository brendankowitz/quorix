// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.Jobs;

/// <summary>The units one rebuild run may still work through.</summary>
internal sealed class Budget(int units)
{
    private int _left = units;

    /// <summary>True once nothing is left.</summary>
    public bool Spent => _left <= 0;

    /// <summary>Spends one unit; false when none was left.</summary>
    public bool TrySpend()
    {
        if (_left <= 0)
        {
            return false;
        }

        _left--;
        return true;
    }
}
