// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Classification;

/// <summary>What to do with a classified text.</summary>
public enum ClassifierVerdict
{
    /// <summary>No risk found; publish.</summary>
    Clean = 0,

    /// <summary>Possible risk; publish but quarantine for review (sanctions step 2).</summary>
    Uncertain = 1,

    /// <summary>Confident hit; reject the write.</summary>
    Confident = 2,
}
