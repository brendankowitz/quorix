// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;
using Quorix.Domain.Units;

namespace Quorix.Domain.Tests.Units;

public sealed class UnitsTests
{
    [Fact]
    public void GivenADecimalPrice_WhenConverted_ThenItIsStoredAsExactMicroUnits()
    {
        // Act
        Price price = Price.FromDecimal(72.4m);

        // Assert
        price.Micros.ShouldBe(72_400_000);
        price.ToDecimal().ShouldBe(72.4m);
    }

    [Fact]
    public void GivenADecimalOutsideTheMicroUnitRange_WhenConverted_ThenItIsRejectedWithoutThrowing()
    {
        Price.TryFromDecimal(decimal.MaxValue, out _).ShouldBeFalse();
        Price.TryFromDecimal(decimal.MinValue, out _).ShouldBeFalse();
        MetricValue.TryFromDecimal(9_223_372_036_855m, out _).ShouldBeFalse();
        MetricValue.TryFromDecimal(-9_223_372_036_855m, out _).ShouldBeFalse();
        Price.TryFromDecimal(9_223_372_036_854.775807m, out Price max).ShouldBeTrue();
        max.Micros.ShouldBe(long.MaxValue);
        Price.TryFromDecimal(-9_223_372_036_854.775808m, out Price min).ShouldBeTrue();
        min.Micros.ShouldBe(long.MinValue);
    }

    [Fact]
    public void GivenMoreThanSixDecimalPlaces_WhenConverted_ThenItIsRejectedNotRounded()
    {
        Price.TryFromDecimal(1.0000001m, out _).ShouldBeFalse();
        Should.Throw<ArgumentException>(() => MetricValue.FromDecimal(0.0000001m));
    }

    [Theory]
    [InlineData("71", 71_000_000L)]
    [InlineData("-0.15", -150_000L)]
    [InlineData("71.0000000000000000000000000000000000", 71_000_000L)]
    [InlineData("71.000000000000000000000000000001", null)]
    [InlineData("-71.999999999999999999999999999999", null)]
    [InlineData("71.1234567", null)]
    [InlineData("9223372036854775807", null)]
    [InlineData("7e1", null)]
    [InlineData(".", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void GivenANumberAsText_WhenRead_ThenItIsExactOrRefusedAndNeverRounded(string? text, long? micros)
    {
        MetricValue.TryParse(text, out MetricValue value).ShouldBe(micros is not null);
        value.Micros.ShouldBe(micros ?? 0);
    }

    [Fact]
    public void GivenAnyBasisPointValue_WhenAProbabilityIsMade_ThenItAcceptsExactlyZeroToTenThousand()
    {
        Gen.Int.Sample(bp =>
        {
            if (bp is >= 0 and <= Probability.MaxBasisPoints)
            {
                new Probability(bp).ToDouble().ShouldBeInRange(0, 1);
            }
            else
            {
                Should.Throw<ArgumentOutOfRangeException>(() => new Probability(bp));
            }
        });
    }

    [Fact]
    public void GivenADoubleProbability_WhenConverted_ThenItRoundsToTheNearestBasisPoint()
    {
        Probability.FromDouble(0.55).BasisPoints.ShouldBe(5_500);
        Probability.FromDouble(0.12345).BasisPoints.ShouldBe(1_235);
        Probability.FromDouble(0.3).Complement().BasisPoints.ShouldBe(7_000);
        Should.Throw<ArgumentOutOfRangeException>(() => Probability.FromDouble(double.NaN));
        Should.Throw<ArgumentOutOfRangeException>(() => Probability.FromDouble(1.01));
    }
}
