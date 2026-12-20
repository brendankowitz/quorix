// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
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

        Document document;
        if (File.Exists(full))
        {
            await using FileStream stream = File.OpenRead(full);
            document = await JsonSerializer.DeserializeAsync<Document>(stream, WireJson.Options, cancellationToken)
                ?? throw new InvalidOperationException($"{full} is not an import state file.");
            if (document.Api != apiOrigin || (agentId is not null && document.Agent != agentId))
            {
                lockStream?.Dispose();
                throw new InvalidOperationException($"{full} records imports to {document.Api} as {document.Agent}; pass --state with another file for this API and agent.");
            }
        }
        else
        {
            document = new Document(1, apiOrigin, agentId ?? string.Empty, new Dictionary<string, StateEntry>(StringComparer.Ordinal));
        }

        return new StateFile(full, lockStream, document);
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

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        string temporary = _path + ".tmp";
        await using (FileStream stream = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, _document, WireJson.Printed, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, _path, overwrite: true);
    }

    private sealed record Document(int FormatVersion, string Api, string Agent, Dictionary<string, StateEntry> Items);
}
