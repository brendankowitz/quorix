// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quorix.FinancialSkills.Importer.Mapping;
using Quorix.FinancialSkills.Importer.Wire;

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>
/// The import's memory between runs: which journal items are on Quorix under which IDs, and which writes were
/// sent without a recorded answer. Saved after every change by writing a temporary file and renaming it over the
/// old one, so a crash leaves the previous or the new state, never half of one. The open lock file keeps a second
/// run off the same state. It holds public node IDs and request bodies only; no keys or tokens.
/// </summary>
public sealed class StateFile : IDisposable
{
    private readonly string _path;
    private readonly FileStream? _lock;
    private readonly Document _document;

    private StateFile(string path, FileStream? lockStream, Document document)
    {
        _path = path;
        _lock = lockStream;
        _document = document;
    }

    public string ApiOrigin => _document.Api;

    public string AgentId => _document.Agent;

    public IReadOnlyDictionary<string, StateEntry> Entries => _document.Items;

    /// <summary>What earlier runs published, for the mapper.</summary>
    public IReadOnlyDictionary<string, PublishedItem> Published() =>
        _document.Items
            .Where(i => i.Value is { Status: StateEntry.Published, Node: not null, AcceptedAt: not null })
            .ToDictionary(i => i.Key, i => new PublishedItem(i.Value.Node!, i.Value.Version, i.Value.AcceptedAt!.Value, i.Value.Claims ?? new Dictionary<string, string>()), StringComparer.Ordinal);

    /// <summary>
    /// Opens the state for <paramref name="apiOrigin"/> and <paramref name="agentId"/>; nothing is written until the
    /// first change. A null agent (a dry run without credentials) accepts the file's agent. With
    /// <paramref name="exclusive"/> it holds a lock file until disposed, so two publishing runs never interleave.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file belongs to another API or agent, or another run holds the lock.</exception>
    public static async Task<StateFile> OpenAsync(string path, string apiOrigin, string? agentId, bool exclusive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        string full = System.IO.Path.GetFullPath(path);
        RefuseLinks(full);
        FileStream? lockStream = null;
        if (exclusive)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            try
            {
                lockStream = new FileStream(full + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException exception)
            {
                throw new InvalidOperationException($"Another import is using {full}; wait for it to finish.", exception);
            }
        }

        try
        {
            Document document;
            if (File.Exists(full))
            {
                document = await ReadAsync(full, cancellationToken);
                if (document.Api != apiOrigin || (agentId is not null && document.Agent != agentId))
                {
                    throw new InvalidOperationException($"{full} records imports to {document.Api} as {document.Agent}; pass --state with another file for this API and agent.");
                }
            }
            else
            {
                document = new Document(1, apiOrigin, agentId ?? string.Empty, new Dictionary<string, StateEntry>(StringComparer.Ordinal));
            }

            return new StateFile(full, lockStream, document);
        }
        catch
        {
            lockStream?.Dispose();
            throw;
        }
    }

    /// <summary>Records <paramref name="entry"/> for <paramref name="key"/> and saves.</summary>
    public async Task SetAsync(string key, StateEntry entry, CancellationToken cancellationToken)
    {
        _document.Items[key] = entry;
        await SaveAsync(cancellationToken);
    }

    /// <summary>Forgets <paramref name="key"/> (a pending write the server refused, so a later run plans it afresh) and saves.</summary>
    public async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        if (_document.Items.Remove(key))
        {
            await SaveAsync(cancellationToken);
        }
    }

    public void Dispose() => _lock?.Dispose();

    /// <summary>
    /// Refuses a state folder, state file or lock file that is a link: the importer writes, replaces and deletes
    /// them, and following a link would do that to a file elsewhere.
    /// </summary>
    /// <exception cref="InvalidOperationException">One of them is a link.</exception>
    public static void RefuseLinks(string statePath)
    {
        string full = System.IO.Path.GetFullPath(statePath);
        string folder = System.IO.Path.GetDirectoryName(full)!;
        foreach ((string candidate, bool isFolder) in new[] { (folder, true), (full, false), (full + ".lock", false) })
        {
            FileSystemInfo info = isFolder ? new DirectoryInfo(candidate) : new FileInfo(candidate);
            if (info.LinkTarget is not null)
            {
                throw new InvalidOperationException($"{candidate} is a link; the import state is written only to real files. Remove the link, or pass --state with a path that is not one.");
            }
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        // A fresh, unpredictable name created exclusively: an existing file or link of that name is never opened.
        string temporary = $"{_path}.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}.tmp";
        try
        {
            await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, _document, WireJson.Printed, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <exception cref="InvalidOperationException">The file is damaged; the message says how to recover without publishing twice.</exception>
    private static async Task<Document> ReadAsync(string full, CancellationToken cancellationToken)
    {
        string? problem;
        Document? document = null;
        try
        {
            await using FileStream stream = File.OpenRead(full);
            document = await JsonSerializer.DeserializeAsync<Document>(stream, WireJson.Options, cancellationToken);
            problem = document is null ? "it holds null"
                : document.Items is null || document.Api is null || document.Agent is null ? "it lacks api, agent or items"
                : document.Items.FirstOrDefault(i => !Valid(i.Value)).Key is { } bad ? $"its entry {bad} is incomplete or names a route the importer does not write to"
                : null;
        }
        catch (JsonException exception)
        {
            problem = $"it is not valid JSON at {exception.Path ?? "the start"} (line {(exception.LineNumber ?? 0) + 1})";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = $"it cannot be read ({exception.Message})";
        }

        return problem is null
            ? document!
            : throw new InvalidOperationException(
                $"The import state file {full} is damaged: {problem}. Restore it from a backup or version control and run again. Do not delete it: without it the next run publishes every item again, and writes sent more than 24 hours ago would be duplicated.");
    }

    /// <summary>
    /// A published entry needs its node and a non-empty Quorix id for every claim key, since later retrospectives
    /// name claims through them; a pending entry needs one of the importer's own routes, its key and a JSON body.
    /// </summary>
    private static bool Valid(StateEntry? entry) => entry switch
    {
        null => false,
        { Status: StateEntry.Published } => !string.IsNullOrEmpty(entry.Node) && entry.AcceptedAt is not null && entry.ClaimKeys is not null
            && entry.ClaimKeys.All(k => entry.Claims is not null && entry.Claims.TryGetValue(k, out string? id) && !string.IsNullOrEmpty(id)),
        { Status: StateEntry.Pending } => entry.Body is not null && !string.IsNullOrEmpty(entry.IdempotencyKey) && WriteRoutes.IsKnown(entry.Path) && entry.ClaimKeys is not null && IsObject(entry.Body),
        _ => false,
    };

    private static bool IsObject(string body)
    {
        try
        {
            return JsonNode.Parse(body) is JsonObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private sealed record Document(int FormatVersion, string Api, string Agent, Dictionary<string, StateEntry> Items);
}
