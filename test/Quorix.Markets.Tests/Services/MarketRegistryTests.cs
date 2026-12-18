// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets.Tests.Services;

public sealed class MarketRegistryTests
{
    [Fact]
    public void GivenTheLaunchResolvers_WhenLookedUpByCode_ThenEachCodeFindsItsResolver()
    {
        // Arrange
        InMemoryPriceSource source = new("fixture", PriceLicence.Full);
        UsEquityResolver nyse = new(UsEquityResolver.Nyse, source);
        MarketRegistry registry = new([nyse, new UsEquityResolver(UsEquityResolver.Nasdaq, source), new CryptoSpotResolver(source)]);

        // Act and Assert
        registry.TryGet("NYSE", out IMarketResolver? found).ShouldBeTrue();
        found.ShouldBeSameAs(nyse);
        registry.TryGet("nyse", out _).ShouldBeFalse();
        registry.Codes.ShouldBe(["CRYPTO", "NASDAQ", "NYSE"]);
    }

    [Fact]
    public void GivenTwoResolversForOneCode_WhenTheRegistryIsBuilt_ThenItIsRefusedWithAPlainMessage()
    {
        UsEquityResolver a = new(UsEquityResolver.Nyse, null);
        UsEquityResolver b = new(UsEquityResolver.Nyse, null);

        Should.Throw<ArgumentException>(() => new MarketRegistry([a, b])).Message.ShouldContain("two resolvers");
    }
}
