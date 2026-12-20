// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.FinancialSkills.Importer.Cli;
using Quorix.FinancialSkills.Importer.Tests.Infrastructure;

namespace Quorix.FinancialSkills.Importer.Tests.Cli;

/// <summary>The config file: a null or blank entry is a config error naming the member, never a crash later in the run.</summary>
public sealed class ImportConfigTests
{
    [Theory]
    [InlineData("""{"markets": {"KO": null}}""", "markets.KO")]
    [InlineData("""{"markets": {"KO": " "}}""", "markets.KO")]
    [InlineData("""{"strategies": {"value": null}}""", "strategies.value")]
    [InlineData("""{"learnings": {"L1": null}}""", "learnings.L1")]
    [InlineData("""{"learnings": {"L1": {"parameter": "required_return", "delta": "0.01", "direction": "conservative", "context": {"sector": null}}}}""", "learnings.L1.context")]
    [InlineData("""{"learnings": {"L1": {"parameter": "required_return", "delta": "0.01", "direction": "conservative", "context": {"sector": [null]}}}}""", "learnings.L1.context")]
    public async Task GivenANullConfigEntry_WhenLoaded_ThenItIsAFormatErrorNamingTheMember(string json, string member)
    {
        // Arrange
        using TemporaryJournal folder = new TemporaryJournal().Write("quorix-import.json", json);

        // Act
        FormatException refused = await Should.ThrowAsync<FormatException>(() => ImportConfig.LoadAsync(Path.Combine(folder.Root, "quorix-import.json"), TestContext.Current.CancellationToken));

        // Assert
        refused.Message.ShouldStartWith(member);
    }

    [Theory]
    [InlineData("""{"markets": {"KO": "NYSE", "ko": "NASDAQ"}}""")]
    [InlineData("""{"markets": {"KO": "NYSE", " KO ": "NYSE"}}""")]
    public async Task GivenTwoMarketKeysForOneTicker_WhenLoaded_ThenItIsAFormatErrorNotACrashLater(string json)
    {
        using TemporaryJournal folder = new TemporaryJournal().Write("quorix-import.json", json);

        FormatException refused = await Should.ThrowAsync<FormatException>(() => ImportConfig.LoadAsync(Path.Combine(folder.Root, "quorix-import.json"), TestContext.Current.CancellationToken));

        refused.Message.ShouldContain("names the same ticker as another key (KO)");
    }

    [Fact]
    public async Task GivenMarketKeysAndCodesInAnyCase_WhenLoaded_ThenTheyAreNormalised()
    {
        using TemporaryJournal folder = new TemporaryJournal().Write("quorix-import.json", """{"markets": {" ko ": "nyse"}}""");

        ImportConfig config = await ImportConfig.LoadAsync(Path.Combine(folder.Root, "quorix-import.json"), TestContext.Current.CancellationToken);

        config.Markets!.ShouldBe(new Dictionary<string, string> { ["KO"] = "NYSE" });
    }

    [Theory]
    [InlineData("none", new string[0])]
    [InlineData(" NONE ", new string[0])]
    [InlineData("ko, msft", new[] { "KO", "MSFT" })]
    [InlineData("", null)]
    [InlineData(" ", null)]
    [InlineData(",", null)]
    [InlineData("KO,,MSFT", null)]
    [InlineData("KO,none", null)]
    public void GivenAHoldingsValue_WhenParsed_ThenOnlyAnExplicitNoneMeansNone(string text, string[]? expected)
    {
        bool parsed = ImportSettings.TryParseHoldings(text, out IReadOnlySet<string>? holdings, out string? error);

        if (expected is null)
        {
            parsed.ShouldBeFalse();
            error!.ShouldContain("exactly none");
        }
        else
        {
            parsed.ShouldBeTrue();
            holdings!.Order(StringComparer.Ordinal).ShouldBe(expected);
        }
    }
}
