// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text.Json;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Wire;

namespace Quorix.FinancialSkills.Importer.Cli;

/// <summary>
/// The optional config file (<c>quorix-import.json</c>): the per-ticker markets, existing strategies to declare,
/// and the parameter change each journal learning stands for. Enum values are snake_case, as on the wire.
/// </summary>
public sealed record ImportConfig(
    IReadOnlyDictionary<string, string>? Markets = null,
    IReadOnlyDictionary<string, StrategyVersion>? Strategies = null,
    IReadOnlyDictionary<string, ImportConfig.Learning>? Learnings = null)
{
    public const string DefaultFileName = "quorix-import.json";

    public static ImportConfig Empty { get; } = new();

    /// <exception cref="FormatException">The file is not valid, naming the member to fix.</exception>
    public static async Task<ImportConfig> LoadAsync(string path, CancellationToken cancellationToken)
    {
        ImportConfig? config;
        try
        {
            await using FileStream stream = File.OpenRead(path);
            config = await JsonSerializer.DeserializeAsync<ImportConfig>(stream, WireJson.Options, cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new FormatException($"The config file {path} is not valid at {exception.Path}: {exception.Message}", exception);
        }

        config ??= Empty;

        // Tickers and market codes are matched trimmed and upper-cased, as the journal's tickers are read; two
        // keys that normalise alike would be one ticker with two markets.
        Dictionary<string, string> markets = new(StringComparer.Ordinal);
        foreach ((string ticker, string? market) in config.Markets ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(market) || string.IsNullOrWhiteSpace(ticker))
            {
                throw new FormatException($"markets.{ticker} must be a market code such as NYSE, keyed by a ticker.");
            }

            if (!markets.TryAdd(ticker.Trim().ToUpperInvariant(), market.Trim().ToUpperInvariant()))
            {
                throw new FormatException($"markets.{ticker} names the same ticker as another key ({ticker.Trim().ToUpperInvariant()}); keep one.");
            }
        }

        config = config with { Markets = markets };

        foreach ((string family, StrategyVersion? strategy) in config.Strategies ?? new Dictionary<string, StrategyVersion>())
        {
            if (strategy is null
                || family is not (ThesisMapper.ValueFamily or ThesisMapper.SpeculativeFamily)
                || !NodeRef.TryParse(strategy.Id, out NodeRef id) || id.Type != NodeType.Strategy || strategy.Version < 1)
            {
                throw new FormatException($"strategies.{family} must be keyed value or speculative and give an st_… id with a version of 1 or more.");
            }
        }

        foreach ((string id, Learning? learning) in config.Learnings ?? new Dictionary<string, Learning>())
        {
            if (learning is null)
            {
                throw new FormatException($"learnings.{id} must be an object with parameter, delta, direction and context.");
            }

            if (learning.Context is { } context && context.Any(d => d.Value is null || d.Value.Any(string.IsNullOrWhiteSpace)))
            {
                throw new FormatException($"learnings.{id}.context must map each dimension to a list of tags.");
            }

            if (learning.Delta is null
                || !decimal.TryParse(learning.Delta, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal delta)
                || ThesisMapper.Decimal(delta) is null
                || !Enum.IsDefined(learning.Parameter)
                || !Enum.IsDefined(learning.Direction))
            {
                throw new FormatException($"learnings.{id} needs parameter, direction and a delta string with at most six decimal places.");
            }
        }

        return config;
    }

    /// <summary>The structured form of one journal learning; context maps dimension names to tags.</summary>
    public sealed record Learning(StrategyParameter Parameter, string Delta, LearningDirection Direction, IReadOnlyDictionary<string, IReadOnlyList<string>>? Context = null)
    {
        public LearningMapping ToMapping() => new(Parameter, Delta, Direction, Context ?? new Dictionary<string, IReadOnlyList<string>>());
    }
}
