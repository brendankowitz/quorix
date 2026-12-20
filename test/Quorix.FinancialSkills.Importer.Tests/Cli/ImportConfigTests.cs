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
}
