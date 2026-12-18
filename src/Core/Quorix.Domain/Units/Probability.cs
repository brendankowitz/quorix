// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Units;

/// <summary>A probability in integer basis points, 0 to 10,000 inclusive.</summary>
public readonly record struct Probability : IComparable<Probability>
{
    /// <summary>Basis points in certainty (probability 1).</summary>
    public const int MaxBasisPoints = 10_000;

    /// <summary>Creates a probability.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 10,000.</exception>
    public Probability(int basisPoints)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(basisPoints);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(basisPoints, MaxBasisPoints);
        BasisPoints = basisPoints;
    }

    /// <summary>The probability in basis points.</summary>
    public int BasisPoints { get; }

    /// <summary>One half.</summary>
    public static Probability Half => new(MaxBasisPoints / 2);

    /// <summary>Converts a probability in [0, 1], rounding to the nearest basis point.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a number in [0, 1].</exception>
    public static Probability FromDouble(double value)
    {
        if (double.IsNaN(value) || value < 0 || value > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A probability is between 0 and 1.");
        }

        return new Probability((int)Math.Round(value * MaxBasisPoints, MidpointRounding.AwayFromZero));
    }

    /// <summary>The probability in [0, 1].</summary>
    public double ToDouble() => BasisPoints / (double)MaxBasisPoints;

    /// <summary>The probability of the opposite outcome.</summary>
    public Probability Complement() => new(MaxBasisPoints - BasisPoints);

    public int CompareTo(Probability other) => BasisPoints.CompareTo(other.BasisPoints);

    public static bool operator <(Probability left, Probability right) => left.BasisPoints < right.BasisPoints;

    public static bool operator <=(Probability left, Probability right) => left.BasisPoints <= right.BasisPoints;

    public static bool operator >(Probability left, Probability right) => left.BasisPoints > right.BasisPoints;

    public static bool operator >=(Probability left, Probability right) => left.BasisPoints >= right.BasisPoints;

    public override string ToString() => ToDouble().ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}
