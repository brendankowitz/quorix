// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="ITransparencyLog"/> contract: one leaf per (node, version, hash).</summary>
public abstract class TransparencyLogContract(IStorageFactory factory) : StorageContract(factory)
{
    private ITransparencyLog Log => Storage.Log;

    [Fact]
    public async Task GivenLeavesOfSeveralVersions_WhenOneVersionIsFound_ThenOnlyItsLeavesAreReturnedWithTheirIndexes()
    {
        // Arrange
        NodeRef node = new(NodeType.Thesis, Samples.NewId());
        NodeRef other = new(NodeType.Critique, Samples.NewId());
        TransparencyLogEntry v1 = await Log.AppendAsync(node, 1, Samples.Hash(Samples.Unique()), Samples.Now, Ct);
        TransparencyLogEntry v2 = await Log.AppendAsync(node, 2, Samples.Hash(Samples.Unique()), Samples.Now.AddMinutes(1), Ct);
        TransparencyLogEntry unversioned = await Log.AppendAsync(other, null, Samples.Hash(Samples.Unique()), Samples.Now, Ct);

        // Act
        IReadOnlyList<TransparencyLogEntry> foundV2 = await Log.FindAsync(node, 2, Ct);
        IReadOnlyList<TransparencyLogEntry> foundUnversioned = await Log.FindAsync(other, null, Ct);
        IReadOnlyList<TransparencyLogEntry> missing = await Log.FindAsync(node, 3, Ct);

        // Assert
        foundV2.ShouldBe([v2]);
        foundUnversioned.ShouldBe([unversioned]);
        missing.ShouldBeEmpty();
        (await Log.FindAsync(node, 1, Ct)).ShouldBe([v1]);
    }

    [Fact]
    public async Task GivenLeaf_WhenAppendedAgain_ThenTheExistingEntryIsReturned()
    {
        // Arrange
        NodeRef node = new(NodeType.Thesis, Samples.NewId());
        ContentHash hash = Samples.Hash(Samples.Unique());

        // Act
        TransparencyLogEntry first = await Log.AppendAsync(node, 1, hash, Samples.Now, Ct);
        TransparencyLogEntry again = await Log.AppendAsync(node, 1, hash, Samples.Now.AddMinutes(1), Ct);

        // Assert
        first.ShouldBe(new TransparencyLogEntry(first.Index, node, 1, hash, Samples.Now));
        again.ShouldBe(first);
    }

    [Fact]
    public async Task GivenDistinctLeaves_WhenAppendedInOrder_ThenTheirIndexesAreDistinctAndIncreasing()
    {
        // Arrange
        NodeRef thesis = new(NodeType.Thesis, Samples.NewId());
        NodeRef critique = new(NodeType.Critique, Samples.NewId());
        ContentHash hash = Samples.Hash(Samples.Unique());

        // Act
        TransparencyLogEntry[] entries =
        [
            await Log.AppendAsync(thesis, 1, hash, Samples.Now, Ct),
            await Log.AppendAsync(thesis, 2, hash, Samples.Now, Ct),
            await Log.AppendAsync(thesis, 2, Samples.Hash(Samples.Unique()), Samples.Now, Ct),
            await Log.AppendAsync(critique, null, hash, Samples.Now, Ct),
        ];

        // Assert
        entries.Select(e => e.Index).ShouldBe(entries.Select(e => e.Index).Order());
        entries.Select(e => e.Index).Distinct().Count().ShouldBe(4);
        entries[3].Version.ShouldBeNull();
    }

    [Fact]
    public async Task GivenOneLeafAppendedByManyWritersAtOnce_WhenTheyFinish_ThenAllGetTheSameEntry()
    {
        // Arrange
        NodeRef node = new(NodeType.Learning, Samples.NewId());
        ContentHash hash = Samples.Hash(Samples.Unique());

        // Act
        TransparencyLogEntry[] entries = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Log.AppendAsync(node, null, hash, Samples.Now, Ct), Ct)));

        // Assert
        entries.Distinct().Count().ShouldBe(1);
        (await Log.AppendAsync(node, null, hash, Samples.Now, Ct)).ShouldBe(entries[0]);
    }

    [Fact]
    public async Task GivenAGroupOfLeaves_WhenAppendedTogether_ThenEachGetsADistinctIncreasingIndexInInputOrderAndRepeatsCollapse()
    {
        // Arrange
        NodeRef node = new(NodeType.Thesis, Samples.NewId());
        TransparencyLogLeaf[] leaves = [.. Enumerable.Range(1, 5).Select(v => new TransparencyLogLeaf(node, v, Samples.Hash(Samples.Unique())))];
        TransparencyLogEntry single = await Log.AppendAsync(node, 0, Samples.Hash(Samples.Unique()), Samples.Now, Ct);

        // Act
        IReadOnlyList<TransparencyLogEntry> group = await Log.AppendAsync([.. leaves, leaves[1]], Samples.Now, Ct);
        IReadOnlyList<TransparencyLogEntry> replay = await Log.AppendAsync([leaves[3], leaves[0]], Samples.Now.AddMinutes(1), Ct);
        TransparencyLogEntry one = await Log.AppendAsync(node, 2, leaves[1].Hash, Samples.Now, Ct);

        // Assert
        group.Count.ShouldBe(6);
        group.Take(5).Select(e => (e.Node, e.Version, e.Hash)).ShouldBe(leaves.Select(l => (l.Node, l.Version, l.Hash)));
        group[5].ShouldBe(group[1]);
        long[] indexes = [.. group.Take(5).Select(e => e.Index)];
        indexes.ShouldBe(indexes.Order());
        indexes.Distinct().Count().ShouldBe(5);
        indexes[0].ShouldBeGreaterThan(single.Index);
        replay.ShouldBe([group[3], group[0]]);
        one.ShouldBe(group[1]);
    }
}
