// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Configuration;

/// <summary>
/// The markets, known instruments and the controlled context vocabulary, as configured by the host.
/// Read-only reference data: <c>qx_markets</c> returns it and the leaderboards use instrument liquidity tiers.
/// </summary>
public sealed record MarketCatalog
{
    /// <summary>Supported markets.</summary>
    public ImmutableArray<Market> Markets { get; init => field = value.IsDefault ? [] : value; } = [];

    /// <summary>Known instruments with their liquidity tier. An instrument missing here is treated as below the liquidity floor.</summary>
    public ImmutableArray<Instrument> Instruments { get; init => field = value.IsDefault ? [] : value; } = [];

    /// <summary>Allowed tags per context dimension.</summary>
    public ImmutableDictionary<ContextDimension, ImmutableArray<string>> Vocabulary { get; init; } =
        ImmutableDictionary<ContextDimension, ImmutableArray<string>>.Empty;

    /// <summary>The instrument, or null when it is not in the catalog.</summary>
    public Instrument? FindInstrument(InstrumentRef instrument) => Instruments.FirstOrDefault(i => i.Ref == instrument);
}
