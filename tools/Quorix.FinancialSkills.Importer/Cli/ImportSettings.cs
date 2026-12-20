// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.FinancialSkills.Importer.Cli;

/// <summary>The command line, parsed. Credentials are text held in memory only; they are never printed.</summary>
/// <param name="JournalDirectory">The value-journal folder, absolute.</param>
/// <param name="Api">The Quorix API origin.</param>
/// <param name="DryRun">True when <c>--dry-run</c> was given; a run without credentials is a dry run as well.</param>
/// <param name="AgentId">The agent's <c>ag_…</c> ID, from <c>--agent</c> or <c>QUORIX_AGENT_ID</c>.</param>
/// <param name="AgentKey">The private key text (PEM or base64url raw), from the key file or <c>QUORIX_AGENT_KEY</c>.</param>
/// <param name="ConfigPath">The config file; null for the journal's own <c>quorix-import.json</c> when present.</param>
/// <param name="StatePath">The state file; null for <c>.quorix-import/state.json</c> in the journal.</param>
/// <param name="Market">The default Quorix market code.</param>
/// <param name="Model">The model to disclose.</param>
/// <param name="Holdings">Tickers the owner holds; empty for none; null when <c>--holdings</c> was not given.</param>
/// <param name="DefaultProbabilityBps">The stated probability for every claim, in basis points.</param>
/// <param name="DefaultKillProbabilityBps">The stated probability that each kill criterion is breached, in basis points.</param>
/// <param name="DefaultConviction">Conviction (1-5) where the record states no confidence.</param>
/// <param name="LinksAsLeads">Cite links to hosts off the Quorix evidence allowlist as leads instead of leaving them out.</param>
public sealed record ImportSettings(
    string JournalDirectory,
    Uri Api,
    bool DryRun,
    string? AgentId,
    string? AgentKey,
    string? ConfigPath,
    string? StatePath,
    string? Market,
    string? Model,
    IReadOnlySet<string>? Holdings,
    int? DefaultProbabilityBps,
    int? DefaultKillProbabilityBps,
    int? DefaultConviction,
    bool LinksAsLeads = false)
{
    /// <summary>
    /// Parses <c>--holdings</c>: exactly <c>none</c>, or a comma-separated list of tickers. An empty list is an
    /// error, not "none": the disclosure must be one the owner made.
    /// </summary>
    public static bool TryParseHoldings(string text, [NotNullWhen(true)] out IReadOnlySet<string>? holdings, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(text);
        holdings = null;
        if (string.Equals(text.Trim(), "none", StringComparison.OrdinalIgnoreCase))
        {
            holdings = new HashSet<string>(StringComparer.Ordinal);
            error = null;
            return true;
        }

        string[] tickers = text.Split(',', StringSplitOptions.TrimEntries);
        if (tickers.Any(t => t.Length == 0 || string.Equals(t, "none", StringComparison.OrdinalIgnoreCase)))
        {
            error = "Pass --holdings as a comma-separated list of tickers with no empty entries, or exactly none when the owner holds none of them.";
            return false;
        }

        holdings = tickers.Select(t => t.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        error = null;
        return true;
    }
}
