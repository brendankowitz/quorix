// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.MarketData.Tests;

public sealed class MarketDataConfigurationTests
{
    [Fact]
    public void GivenNoSettings_WhenRead_ThenTheDefaultsApplyAndEdgarIsUnusableWithoutAUserAgent()
    {
        // Act
        MarketDataOptions options = MarketDataConfiguration.Read(_ => null);

        // Assert
        options.SecEdgar.Enabled.ShouldBeTrue();
        options.SecEdgar.IsUsable.ShouldBeFalse("EDGAR's fair-access policy needs a declared User-Agent");
        options.SecEdgar.MaxRequestsPerSecond.ShouldBe(8);
        options.SecEdgar.DataUrl.ShouldBe(new Uri("https://data.sec.gov/"));
        options.EcbFx.Enabled.ShouldBeTrue();
        options.EcbFx.DataUrl.ShouldBe(new Uri("https://data-api.ecb.europa.eu/service/"));
    }

    [Fact]
    public void GivenSettings_WhenRead_ThenEachIsApplied()
    {
        // Arrange
        Dictionary<string, string> settings = new(StringComparer.Ordinal)
        {
            ["Resolvers:SecEdgar:UserAgent"] = "Quorix-Test/1.0",
            ["Resolvers:SecEdgar:MaxRequestsPerSecond"] = "4",
            ["Resolvers:SecEdgar:TickersUrl"] = "https://mirror.example/company_tickers.json",
            ["Resolvers:EcbFx:Enabled"] = "false",
            ["Resolvers:EcbFx:DataUrl"] = "https://mirror.example/ecb/",
        };

        // Act
        MarketDataOptions options = MarketDataConfiguration.Read(key => settings.GetValueOrDefault(key));

        // Assert
        options.SecEdgar.IsUsable.ShouldBeTrue();
        options.SecEdgar.MaxRequestsPerSecond.ShouldBe(4);
        options.SecEdgar.TickersUrl.ShouldBe(new Uri("https://mirror.example/company_tickers.json"));
        options.EcbFx.Enabled.ShouldBeFalse();
        options.EcbFx.DataUrl.ShouldBe(new Uri("https://mirror.example/ecb/"));
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("10", 10)]
    public void GivenARequestRateWithinSecsLimit_WhenRead_ThenItIsUsed(string value, int expected)
    {
        MarketDataConfiguration.Read(k => k == "Resolvers:SecEdgar:MaxRequestsPerSecond" ? value : null).SecEdgar.MaxRequestsPerSecond.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Resolvers:SecEdgar:Enabled", "yes")]
    [InlineData("Resolvers:SecEdgar:MaxRequestsPerSecond", "0")]
    [InlineData("Resolvers:SecEdgar:MaxRequestsPerSecond", "11")]
    [InlineData("Resolvers:SecEdgar:MaxRequestsPerSecond", "-1")]
    [InlineData("Resolvers:SecEdgar:DataUrl", "http://data.sec.gov/")]
    [InlineData("Resolvers:SecEdgar:DataUrl", "https://data.sec.gov/api")]
    [InlineData("Resolvers:EcbFx:DataUrl", "not a url")]
    public void GivenAMalformedSetting_WhenRead_ThenItIsRefusedNamingTheKey(string key, string value)
    {
        InvalidOperationException failure = Should.Throw<InvalidOperationException>(() => MarketDataConfiguration.Read(k => k == key ? value : null));

        failure.Message.ShouldStartWith(key);
    }
}
