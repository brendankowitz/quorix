// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.FinancialSkills.Importer.Journal;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Publishing;
using Quorix.FinancialSkills.Importer.Wire;

namespace Quorix.FinancialSkills.Importer.Cli;

/// <summary>
/// One run of <c>quorix-import</c>: read the journal, plan against the state of earlier runs, then print the plan
/// (dry run) or publish it and print the outcome. JSON goes to <c>stdout</c>; a one-line summary to <c>stderr</c>.
/// </summary>
public static class ImportRunner
{
    public const int Success = 0;
    public const int UsageError = 1;
    public const int SomeFailed = 2;

    public static async Task<int> RunAsync(ImportSettings settings, HttpClient http, TimeProvider timeProvider, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (settings.Api.Scheme != Uri.UriSchemeHttps && !(settings.Api.Scheme == Uri.UriSchemeHttp && settings.Api.IsLoopback))
        {
            await error.WriteLineAsync($"Use an https --api origin: {settings.Api.GetLeftPart(UriPartial.Authority)} would carry the agent's token and every request unencrypted. Plain http is accepted only for a loopback address.");
            return UsageError;
        }

        bool dryRun = settings.DryRun || settings.AgentId is null || settings.AgentKey is null;
        if (!settings.DryRun && dryRun)
        {
            await error.WriteLineAsync("No agent credentials (--agent and --key-file, or QUORIX_AGENT_ID and QUORIX_AGENT_KEY): running as --dry-run; nothing is published.");
        }

        ImportConfig config;
        ValueJournal journal;
        AgentCredentials? credentials = null;
        try
        {
            string? configPath = settings.ConfigPath ?? DefaultConfig(settings.JournalDirectory);
            config = configPath is null ? ImportConfig.Empty : await ImportConfig.LoadAsync(configPath, cancellationToken);
            journal = await JournalReader.ReadAsync(settings.JournalDirectory, cancellationToken);
            if (!dryRun)
            {
                credentials = AgentCredentials.Create(settings.AgentId!, settings.AgentKey!);
            }
        }
        catch (Exception exception) when (exception is FormatException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(exception.Message);
            return UsageError;
        }

        using (credentials)
        {
            string origin = settings.Api.GetLeftPart(UriPartial.Authority);
            string statePath = settings.StatePath ?? Path.Combine(settings.JournalDirectory, ".quorix-import", "state.json");
            StateFile state;
            try
            {
                state = await StateFile.OpenAsync(statePath, origin, credentials?.AgentId ?? settings.AgentId, exclusive: !dryRun, cancellationToken);
            }
            catch (InvalidOperationException exception)
            {
                await error.WriteLineAsync(exception.Message);
                return UsageError;
            }

            using (state)
            {
                ImportOptions options = new(
                    timeProvider.GetUtcNow(),
                    settings.Market,
                    (config.Markets ?? new Dictionary<string, string>()).ToDictionary(m => m.Key.Trim().ToUpperInvariant(), m => m.Value, StringComparer.Ordinal),
                    settings.Model,
                    settings.Holdings,
                    settings.DefaultProbabilityBps,
                    settings.DefaultKillProbabilityBps,
                    settings.DefaultConviction,
                    config.Strategies ?? new Dictionary<string, StrategyVersion>(),
                    (config.Learnings ?? new Dictionary<string, ImportConfig.Learning>()).ToDictionary(l => l.Key, l => l.Value.ToMapping(), StringComparer.Ordinal),
                    settings.LinksAsLeads);
                ImportPlan plan = PendingReplays.Merge(JournalMapper.Map(journal, options, state.Published()), state.Entries);
                if (dryRun)
                {
                    await WriteAsync(output, new
                    {
                        Mode = "dry-run",
                        Api = origin,
                        Summary = new { Ready = plan.Count(PlanStatus.Ready), Published = plan.Count(PlanStatus.Published), Deferred = plan.Count(PlanStatus.Deferred), Invalid = plan.Count(PlanStatus.Invalid) },
                        plan.Warnings,
                        plan.Items,
                    }, cancellationToken);
                    await error.WriteLineAsync($"Dry run: {plan.Count(PlanStatus.Ready)} ready, {plan.Count(PlanStatus.Published)} already published, {plan.Count(PlanStatus.Deferred)} deferred, {plan.Count(PlanStatus.Invalid)} invalid. Nothing was published.");
                    return Success;
                }

                PublishReport report = await new Publisher(new QuorixClient(http, settings.Api, credentials!, timeProvider), state, timeProvider).PublishAsync(plan, cancellationToken);
                Dictionary<string, PlannedWrite> planned = plan.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                await WriteAsync(output, new
                {
                    Mode = "publish",
                    Api = origin,
                    Summary = new
                    {
                        Created = report.Count(ItemOutcome.Created),
                        Skipped = report.Count(ItemOutcome.Skipped),
                        Deferred = report.Count(ItemOutcome.Deferred),
                        Invalid = report.Count(ItemOutcome.Invalid),
                        Failed = report.Count(ItemOutcome.Failed),
                    },
                    report.StoppedBecause,
                    plan.Warnings,
                    Items = report.Items.Select(r => new { r.Key, r.Outcome, r.Node, r.Message, r.Problem, planned[r.Key].Warnings, planned[r.Key].Errors }),
                }, cancellationToken);
                await error.WriteLineAsync($"Published: {report.Count(ItemOutcome.Created)} created, {report.Count(ItemOutcome.Skipped)} skipped, {report.Count(ItemOutcome.Deferred)} deferred, {report.Count(ItemOutcome.Invalid)} invalid, {report.Count(ItemOutcome.Failed)} failed."
                    + (report.StoppedBecause is null ? string.Empty : $" Stopped early: {report.StoppedBecause}."));
                return report.Count(ItemOutcome.Failed) > 0 ? SomeFailed : Success;
            }
        }
    }

    private static string? DefaultConfig(string journal)
    {
        string path = Path.Combine(journal, ImportConfig.DefaultFileName);
        return File.Exists(path) ? path : null;
    }

    private static async Task WriteAsync<T>(TextWriter output, T value, CancellationToken cancellationToken)
    {
        await output.WriteLineAsync(JsonSerializer.Serialize(value, WireJson.Printed).AsMemory(), cancellationToken);
    }
}
