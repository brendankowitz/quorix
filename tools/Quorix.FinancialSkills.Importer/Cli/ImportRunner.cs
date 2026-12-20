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
            string statePath = settings.StatePath ?? Path.Combine(settings.JournalDirectory, StateFolder, "state.json");
            StateFile state;
            try
            {
                if (settings.StatePath is null)
                {
                    RefuseLinksInStateFolder(Path.Combine(settings.JournalDirectory, StateFolder));
                }

                state = await StateFile.OpenAsync(statePath, origin, credentials?.AgentId ?? settings.AgentId, exclusive: !dryRun, cancellationToken);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync(exception is InvalidOperationException ? exception.Message : $"The import state at {statePath} cannot be opened for writing ({exception.Message}); pass --state with a writable path.");
                return UsageError;
            }

            using (state)
            {
                ImportOptions options = new(
                    timeProvider.GetUtcNow(),
                    settings.Market,
                    config.Markets ?? new Dictionary<string, string>(),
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

    /// <summary>
    /// The HTTP handler for a run. Redirects are not followed: a redirected write or token request would carry
    /// the agent's assertion, token or a saved body to a location the <c>--api</c> check never saw; the
    /// redirect is reported as the answer instead.
    /// </summary>
    public static HttpMessageHandler CreateHandler() => new SocketsHttpHandler { AllowAutoRedirect = false };

    /// <summary>The folder inside the journal that holds the default state file.</summary>
    public const string StateFolder = ".quorix-import";

    /// <summary>
    /// The journal is supplied input, so the state folder it holds is refused when it, or anything in it, is a
    /// link: the importer creates, replaces and deletes files there.
    /// </summary>
    private static void RefuseLinksInStateFolder(string folder)
    {
        DirectoryInfo directory = new(folder);
        if (directory.LinkTarget is not null)
        {
            throw new InvalidOperationException($"{folder} is a link; the import state is written only inside the journal. Remove the link, or pass --state with a path outside the journal.");
        }

        if (directory.Exists && directory.EnumerateFileSystemInfos().FirstOrDefault(e => e.LinkTarget is not null) is { } link)
        {
            throw new InvalidOperationException($"{link.FullName} is a link; the import state folder holds only the importer's own files. Remove it, or pass --state with a path outside the journal.");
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
