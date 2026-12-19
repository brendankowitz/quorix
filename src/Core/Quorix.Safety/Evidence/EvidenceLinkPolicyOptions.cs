// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Safety.Evidence;

/// <summary>The allowlist for URL evidence. A host matches a listed domain exactly or as a subdomain.</summary>
public sealed record EvidenceLinkPolicyOptions
{
    /// <summary>Regulators and official statistics.</summary>
    public static ImmutableArray<string> DefaultRegulators { get; } =
    [
        "sec.gov", "federalreserve.gov", "treasury.gov", "bls.gov", "bea.gov", "cftc.gov", "finra.org",
        "asic.gov.au", "rba.gov.au", "abs.gov.au", "fca.org.uk", "bankofengland.co.uk", "ons.gov.uk",
        "esma.europa.eu", "ecb.europa.eu", "eurostat.ec.europa.eu", "boj.or.jp", "fsa.go.jp",
    ];

    /// <summary>Exchanges and market operators.</summary>
    public static ImmutableArray<string> DefaultExchanges { get; } =
    [
        "nyse.com", "nasdaq.com", "cboe.com", "cmegroup.com", "theice.com", "asx.com.au",
        "londonstockexchange.com", "deutsche-boerse.com", "euronext.com", "jpx.co.jp", "hkex.com.hk",
        "sgx.com", "tsx.com", "six-group.com",
    ];

    /// <summary>Regulator domains. Defaults to <see cref="DefaultRegulators"/>.</summary>
    public ImmutableArray<string> Regulators { get; init; } = DefaultRegulators;

    /// <summary>Exchange domains. Defaults to <see cref="DefaultExchanges"/>.</summary>
    public ImmutableArray<string> Exchanges { get; init; } = DefaultExchanges;

    /// <summary>Extra domains from configuration.</summary>
    public ImmutableArray<string> Configured { get; init; } = [];
}
