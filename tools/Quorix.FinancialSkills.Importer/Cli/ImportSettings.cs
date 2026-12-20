// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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
    bool LinksAsLeads = false);
