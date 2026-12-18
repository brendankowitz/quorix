// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Markets.Tests.Sources;

public sealed class CsvPriceReaderTests
{
    private static readonly IMarketCalendar Calendar = UsEquityCalendar.Create();

    [Fact]
    public void GivenAValidFileWithHeaderAndComments_WhenParsed_ThenClosesAreAtSessionClosesInOrderWithExactMicroPrices()
    {
        // Arrange
        string csv = "# KO fixture\r\ndate,close\r\n2026-03-10,61.125\r\n\r\n2026-03-09,60\r\n";

        // Act
        CsvParseResult result = CsvPriceReader.Parse(csv, Calendar);

        // Assert
        result.IsValid.ShouldBeTrue();
        result.Closes.Select(c => c.At).ShouldBe([Fixtures.Utc(2026, 3, 9, 20), Fixtures.Utc(2026, 3, 10, 20)]);
        result.Closes[1].Close.Micros.ShouldBe(61_125_000);
    }

    [Fact]
    public void GivenADecimalCommaOrExtraPrecision_WhenParsed_ThenTheRowIsRejectedWithAPlainError()
    {
        CsvParseResult result = CsvPriceReader.Parse("2026-03-09,60.1234567\n2026-03-10,61;5", Calendar);

        result.IsValid.ShouldBeFalse();
        result.Errors.Count.ShouldBe(2);
        result.Errors[0].ShouldStartWith("Line 1:");
        result.Errors[0].ShouldContain("at most six decimal places");
        result.Errors[1].ShouldContain("Line 2");
    }

    [Theory]
    [InlineData("03/09/2026,60", "not a date")]
    [InlineData("2026-03-09,-5", "not a usable close")]
    [InlineData("2026-03-09,abc", "not a usable close")]
    [InlineData("2026-03-09", "two values")]
    [InlineData("2026-03-07,60", "not a trading day")]
    [InlineData("2026-12-25,60", "not a trading day")]
    [InlineData("2031-03-10,60", "outside the calendar's data")]
    public void GivenABadRow_WhenParsed_ThenItIsRejectedAndExplained(string row, string expected)
    {
        CsvParseResult result = CsvPriceReader.Parse(row, Calendar);

        result.Closes.ShouldBeEmpty();
        result.Errors.ShouldHaveSingleItem().ShouldContain(expected);
    }

    [Fact]
    public void GivenADuplicateDate_WhenParsed_ThenTheSecondRowIsRejected()
    {
        CsvParseResult result = CsvPriceReader.Parse("2026-03-09,60\n2026-03-09,61", Calendar);

        result.Closes.Count.ShouldBe(1);
        result.Errors.ShouldHaveSingleItem().ShouldContain("more than once");
    }

    [Fact]
    public async Task GivenAParsedFileLoadedIntoASource_WhenClosesAndTheWatermarkAreRead_ThenTheExplicitWatermarkIsReturned()
    {
        // Arrange
        CsvParseResult result = CsvPriceReader.Parse("2026-03-09,60\n2026-03-10,61", Calendar);
        InMemoryPriceSource source = new("csv", PriceLicence.Full);
        source.Set(Fixtures.Ko, result.Closes, Fixtures.Utc(2026, 3, 10, 20));

        // Act
        IReadOnlyList<PriceObservation> closes = await source.GetClosesAsync(Fixtures.Ko, Fixtures.Utc(2026, 3, 10), Fixtures.Utc(2026, 3, 11), CancellationToken.None);
        DateTimeOffset watermark = await source.GetDataCompleteThroughAsync(Fixtures.Ko, CancellationToken.None);

        // Assert
        closes.ShouldHaveSingleItem().Close.ShouldBe(Fixtures.P(61));
        watermark.ShouldBe(Fixtures.Utc(2026, 3, 10, 20));
    }

    [Fact]
    public void GivenCloseOutOfOrderOrNonPositive_WhenSetOnASource_ThenItIsRefused()
    {
        InMemoryPriceSource source = new("csv", PriceLicence.Full);

        Should.Throw<ArgumentException>(() => source.Set(Fixtures.Ko, [new PriceObservation(Fixtures.Utc(2026, 3, 10), Fixtures.P(1)), new PriceObservation(Fixtures.Utc(2026, 3, 9), Fixtures.P(1))], Fixtures.Utc(2026, 3, 10)));
        Should.Throw<ArgumentException>(() => source.Set(Fixtures.Ko, [new PriceObservation(Fixtures.Utc(2026, 3, 10), new Quorix.Domain.Units.Price(0))], Fixtures.Utc(2026, 3, 10)));
    }
}
