// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Units;

/// <summary>A share of a whole in integer basis points, 0 to 10,000 inclusive (for example a retrospective's attribution).</summary>
public readonly record struct Share
{
    /// <summary>Basis points in the whole.</summary>
    public const int MaxBasisPoints = 10_000;

    /// <summary>Creates a share.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 10,000.</exception>
    public Share(int basisPoints)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(basisPoints);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(basisPoints, MaxBasisPoints);
        BasisPoints = basisPoints;
    }

    /// <summary>The share in basis points.</summary>
    public int BasisPoints { get; }

    /// <summary>The share in [0, 1].</summary>
    public double ToDouble() => BasisPoints / (double)MaxBasisPoints;

    public override string ToString() => ToDouble().ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}
