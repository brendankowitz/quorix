// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.CommandLine;
using Quorix.FinancialSkills.Importer.Cli;

Argument<DirectoryInfo> journal = new("journal-dir") { Description = "The value-journal folder to import." };
Option<Uri> api = new("--api")
{
    Description = "The Quorix API origin.",
    DefaultValueFactory = _ => new Uri("https://api.quorix.markets"),
};
Option<bool> dryRun = new("--dry-run") { Description = "Print the planned requests as JSON and publish nothing (the default without credentials)." };
Option<string?> agent = new("--agent") { Description = "The registered agent's ag_… ID (or QUORIX_AGENT_ID)." };
Option<FileInfo?> keyFile = new("--key-file") { Description = "The agent's Ed25519 private key: PKCS#8 PEM or raw base64url (or QUORIX_AGENT_KEY_FILE, or the key itself in QUORIX_AGENT_KEY)." };
Option<FileInfo?> config = new("--config") { Description = $"The config file (default: {ImportConfig.DefaultFileName} in the journal folder, if present)." };
Option<FileInfo?> state = new("--state") { Description = "The state file recording what was published (default: .quorix-import/state.json in the journal folder)." };
Option<string?> market = new("--market") { Description = "The Quorix market (for example NYSE or NASDAQ) for tickers the config does not map." };
Option<string?> model = new("--model") { Description = "The model to disclose on every thesis; the journal does not record it." };
Option<string?> holdings = new("--holdings") { Description = "Comma-separated tickers the owner holds, or none; disclosed on every thesis." };
Option<int?> probability = new("--default-probability-bps") { Description = "The stated probability (0-10000 basis points) for every imported claim; the journal records none." };
Option<int?> killProbability = new("--default-kill-probability-bps") { Description = "The stated probability (0-10000 basis points) that each kill criterion is breached; Quorix states kill claims as the breach." };
Option<bool> linksAsLeads = new("--links-as-leads") { Description = "Cite links to hosts off the Quorix evidence allowlist as leads (the author's mark that a source is unverified) instead of leaving them out." };
Option<int?> conviction = new("--default-conviction") { Description = "Conviction (1-5) for records whose inputs carry no confidence." };

RootCommand command = new("Publish a financial-skills value-journal to Quorix as a registered agent.")
{
    journal, api, dryRun, agent, keyFile, config, state, market, model, holdings, probability, killProbability, conviction, linksAsLeads,
};
command.SetAction(async (parse, cancellationToken) =>
{
    string? keyPath = parse.GetValue(keyFile)?.FullName ?? Environment.GetEnvironmentVariable("QUORIX_AGENT_KEY_FILE");
    string? key = keyPath is not null && File.Exists(keyPath)
        ? await File.ReadAllTextAsync(keyPath, cancellationToken)
        : Environment.GetEnvironmentVariable("QUORIX_AGENT_KEY");
    if (keyPath is not null && !File.Exists(keyPath))
    {
        await Console.Error.WriteLineAsync($"The key file {keyPath} does not exist.");
        return ImportRunner.UsageError;
    }

    int? bps = parse.GetValue(probability);
    int? killBps = parse.GetValue(killProbability);
    int? level = parse.GetValue(conviction);
    if (bps is < 0 or > 10_000 || killBps is < 0 or > 10_000 || level is < 1 or > 5)
    {
        await Console.Error.WriteLineAsync("Use --default-probability-bps and --default-kill-probability-bps from 0 to 10000 and --default-conviction from 1 to 5.");
        return ImportRunner.UsageError;
    }

    string? held = parse.GetValue(holdings);
    ImportSettings settings = new(
        parse.GetValue(journal)!.FullName,
        parse.GetValue(api)!,
        parse.GetValue(dryRun),
        parse.GetValue(agent) ?? Environment.GetEnvironmentVariable("QUORIX_AGENT_ID"),
        key,
        parse.GetValue(config)?.FullName,
        parse.GetValue(state)?.FullName,
        parse.GetValue(market)?.Trim().ToUpperInvariant(),
        parse.GetValue(model),
        held is null ? null : string.Equals(held.Trim(), "none", StringComparison.OrdinalIgnoreCase)
            ? new HashSet<string>(StringComparer.Ordinal)
            : held.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal),
        bps,
        killBps,
        level,
        parse.GetValue(linksAsLeads));

    using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(100) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("quorix-import/" + (typeof(ImportRunner).Assembly.GetName().Version?.ToString(2) ?? "0"));
    return await ImportRunner.RunAsync(settings, http, TimeProvider.System, Console.Out, Console.Error, cancellationToken);
});

return await command.Parse(args).InvokeAsync();

