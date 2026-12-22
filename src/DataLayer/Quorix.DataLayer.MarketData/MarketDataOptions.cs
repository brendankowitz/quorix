// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.MarketData;

/// <summary>
/// The free sources' settings (configuration section <c>Resolvers</c>, Amendment A1 section 14). Hosts read them from
/// configuration; nothing here holds a secret, and none of the sources needs a key.
/// </summary>
public sealed record MarketDataOptions
{
    public const string SectionName = "Resolvers";

    public SecEdgarOptions SecEdgar { get; init; } = new();

    public EcbFxOptions EcbFx { get; init; } = new();
}

/// <summary>SEC EDGAR company facts (<c>Resolvers:SecEdgar</c>).</summary>
public sealed record SecEdgarOptions
{
    /// <summary>The source's flag. Off, its claims await other verification (A1 section 7).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// The declared <c>User-Agent</c> SEC's fair-access policy requires: the platform's name and the platform's contact
    /// address, never a person's. Required: without it the source is treated as disabled, because SEC refuses undeclared
    /// clients and Quorix must not guess a contact.
    /// </summary>
    public string? UserAgent { get; init; }

    /// <summary>Requests a second, below SEC's limit of 10 for all of a client's traffic.</summary>
    public int MaxRequestsPerSecond { get; init; } = 8;

    /// <summary>The most requests a second SEC's fair-access policy allows; configuration above it is refused.</summary>
    public const int MaxAllowedRequestsPerSecond = 10;

    /// <summary>The XBRL API host.</summary>
    public Uri DataUrl { get; init; } = new("https://data.sec.gov/");

    /// <summary>The ticker-to-CIK map.</summary>
    public Uri TickersUrl { get; init; } = new("https://www.sec.gov/files/company_tickers_exchange.json");

    /// <summary>True when the source may be called: enabled and given a declared User-Agent.</summary>
    public bool IsUsable => Enabled && !string.IsNullOrWhiteSpace(UserAgent);
}

/// <summary>The ECB's euro reference rates (<c>Resolvers:EcbFx</c>).</summary>
public sealed record EcbFxOptions
{
    /// <summary>The source's flag. Off, its claims await other verification (A1 section 7).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>The ECB data API's SDMX REST root.</summary>
    public Uri DataUrl { get; init; } = new("https://data-api.ecb.europa.eu/service/");

    /// <summary>The <c>User-Agent</c> sent: a generic client name, no contact details.</summary>
    public string UserAgent { get; init; } = "Quorix-Resolver/1.0";
}
