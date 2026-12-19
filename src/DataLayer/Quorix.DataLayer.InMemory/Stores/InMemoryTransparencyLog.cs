// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="ITransparencyLog"/>: leaves are numbered 0, 1, 2 in append order.</summary>
public sealed class InMemoryTransparencyLog(InMemoryDatabase database) : ITransparencyLog
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<TransparencyLogEntry> AppendAsync(NodeRef node, int? version, ContentHash hash, DateTimeOffset appendedAt, CancellationToken cancellationToken) =>
        (await AppendAsync([new TransparencyLogLeaf(node, version, hash)], appendedAt, cancellationToken))[0];

    public Task<IReadOnlyList<TransparencyLogEntry>> AppendAsync(IReadOnlyList<TransparencyLogLeaf> leaves, DateTimeOffset appendedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaves);
        foreach (TransparencyLogLeaf leaf in leaves)
        {
            ArgumentNullException.ThrowIfNull(leaf, nameof(leaves));
            ArgumentNullException.ThrowIfNull(leaf.Hash.Value, nameof(leaves));
        }

        lock (_db.Gate)
        {
            List<TransparencyLogEntry> entries = new(leaves.Count);
            foreach (TransparencyLogLeaf leaf in leaves)
            {
                if (!_db.LogLeaves.TryGetValue((leaf.Node, leaf.Version, leaf.Hash), out TransparencyLogEntry? entry))
                {
                    entry = new TransparencyLogEntry(_db.LogLeaves.Count, leaf.Node, leaf.Version, leaf.Hash, appendedAt);
                    _db.LogLeaves[(leaf.Node, leaf.Version, leaf.Hash)] = entry;
                }

                entries.Add(entry);
            }

            return Task.FromResult<IReadOnlyList<TransparencyLogEntry>>(entries);
        }
    }
}
