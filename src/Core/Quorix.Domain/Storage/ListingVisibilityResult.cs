// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What <see cref="IThesisStore.SetInstrumentListingVisibilityAsync"/> did.</summary>
public enum ListingVisibilityResult
{
    /// <summary>The listing changed, or the decision's generation was recorded.</summary>
    Applied = 1,

    /// <summary>The listing already showed the decision at that generation; nothing was written.</summary>
    Unchanged = 2,

    /// <summary>A decision of a later generation is already applied; this one was refused.</summary>
    Stale = 3,
}
