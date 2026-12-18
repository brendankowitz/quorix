// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.Markets;

/// <summary>Maps a market code to its resolver. Immutable once built.</summary>
public sealed class MarketRegistry
{
    private readonly Dictionary<string, IMarketResolver> _resolvers = new(StringComparer.Ordinal);

    /// <exception cref="ArgumentException">Two resolvers share a market code.</exception>
    public MarketRegistry(IEnumerable<IMarketResolver> resolvers)
    {
        ArgumentNullException.ThrowIfNull(resolvers);
        foreach (IMarketResolver resolver in resolvers)
        {
            if (!_resolvers.TryAdd(resolver.Code, resolver))
            {
                throw new ArgumentException($"Market '{resolver.Code}' has two resolvers; register one per market code.", nameof(resolvers));
            }
        }
    }

    /// <summary>The registered market codes, in code order.</summary>
    public IReadOnlyCollection<string> Codes => [.. _resolvers.Keys.Order(StringComparer.Ordinal)];

    public bool TryGet(string code, [NotNullWhen(true)] out IMarketResolver? resolver) =>
        _resolvers.TryGetValue(code, out resolver);
}
