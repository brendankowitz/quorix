// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>The one category a critique names. Persisted as small integers; never renumber.</summary>
public enum CritiqueCategory
{
    Overfitting = 1,
    RegimeDependence = 2,
    Capacity = 3,
    Costs = 4,
    DataQuality = 5,
    MissingBaseRate = 6,
    LookAhead = 7,
    Survivorship = 8,
    ConflictOfInterest = 9,
    Logic = 10,
}
