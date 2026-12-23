// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IContentQuarantineStore"/> contract.</summary>
public abstract class ContentQuarantineStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenPointers_WhenAddedReplayedAndChanged_ThenTheyListNewestFirstInsideTheWindow()
    {
        // Arrange: each test uses its own agent, because the Azure table is shared.
        QxId agent = Samples.NewId();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ContentQuarantinePointer older = Pointer(agent, QxId.MinAt(now.AddMinutes(-2)), now.AddMinutes(-2));
        ContentQuarantinePointer newer = Pointer(agent, QxId.MinAt(now.AddMinutes(-1)), now.AddMinutes(-1));
        ContentQuarantinePointer stale = Pointer(agent, QxId.MinAt(now.AddDays(-40)), now.AddDays(-40));

        // Act
        WriteOutcome created = await Storage.ContentQuarantines.TryAddAsync(newer, Ct);
        WriteOutcome replay = await Storage.ContentQuarantines.TryAddAsync(newer, Ct);
        WriteOutcome changed = await Storage.ContentQuarantines.TryAddAsync(newer with { Subject = new NodeRef(NodeType.Thesis, Samples.NewId()) }, Ct);
        await Storage.ContentQuarantines.TryAddAsync(older, Ct);
        await Storage.ContentQuarantines.TryAddAsync(stale, Ct);
        await Storage.ContentQuarantines.TryAddAsync(Pointer(Samples.NewId(), Samples.NewId(), now), Ct);
        Page<ContentQuarantinePointer> first = await Storage.ContentQuarantines.ListSinceAsync(agent, now.AddDays(-30), 1, null, Ct);
        Page<ContentQuarantinePointer> second = await Storage.ContentQuarantines.ListSinceAsync(agent, now.AddDays(-30), 1, first.ContinuationToken, Ct);

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        first.Items.ShouldHaveSingleItem().ActionId.ShouldBe(newer.ActionId);
        second.Items.ShouldHaveSingleItem().ActionId.ShouldBe(older.ActionId);
        second.ContinuationToken.ShouldBeNull();
        Page<ContentQuarantinePointer> olderOnly = await Storage.ContentQuarantines.ListSinceAsync(agent, now.AddDays(-30), 10, null, Ct, newer.Cursor);
        olderOnly.Items.ShouldHaveSingleItem().ActionId.ShouldBe(older.ActionId);
    }

    [Fact]
    public async Task GivenActionIdsFarFromTheirStarts_WhenListed_ThenOnlyTheStartDecidesTheWindowTheOrderAndTheCursor()
    {
        // Arrange: IDs two days before or after the start they are stored with, against the order of the starts.
        QxId agent = Samples.NewId();
        DateTimeOffset edge = DateTimeOffset.UtcNow.AddDays(-30);
        ContentQuarantinePointer outside = Pointer(agent, QxId.MinAt(edge.AddDays(3)), edge.AddTicks(-1));
        ContentQuarantinePointer atEdge = Pointer(agent, QxId.MinAt(edge.AddDays(2)), edge);
        ContentQuarantinePointer sameStart = Pointer(agent, QxId.MinAt(edge.AddDays(1)), edge);
        ContentQuarantinePointer newest = Pointer(agent, QxId.MinAt(edge.AddDays(-2)), edge.AddTicks(1));
        foreach (ContentQuarantinePointer pointer in new[] { atEdge, outside, newest, sameStart })
        {
            (await Storage.ContentQuarantines.TryAddAsync(pointer, Ct)).ShouldBe(WriteOutcome.Created);
        }

        // Act
        List<ContentQuarantinePointer> listed = await Equivalence.ReadAllAsync(t => Storage.ContentQuarantines.ListSinceAsync(agent, edge, 1, t, Ct));
        List<ContentQuarantinePointer> afterNewest = await Equivalence.ReadAllAsync(t => Storage.ContentQuarantines.ListSinceAsync(agent, edge, 1, t, Ct, newest.Cursor));
        List<ContentQuarantinePointer> afterEdge = await Equivalence.ReadAllAsync(t => Storage.ContentQuarantines.ListSinceAsync(agent, edge, 1, t, Ct, atEdge.Cursor));

        // Assert
        listed.ShouldBe([newest, atEdge, sameStart]);
        afterNewest.ShouldBe([atEdge, sameStart]);
        afterEdge.ShouldBe([sameStart]);
    }

    [Fact]
    public async Task GivenOneActionWithTwoStarts_WhenAdded_ThenTheyAreTwoPointers()
    {
        QxId agent = Samples.NewId();
        ContentQuarantinePointer pointer = Pointer(agent, Samples.NewId(), DateTimeOffset.UtcNow);

        await Storage.ContentQuarantines.TryAddAsync(pointer, Ct);
        WriteOutcome other = await Storage.ContentQuarantines.TryAddAsync(pointer with { StartsAt = pointer.StartsAt.AddTicks(1) }, Ct);

        other.ShouldBe(WriteOutcome.Created);
    }

    private static ContentQuarantinePointer Pointer(QxId agent, QxId action, DateTimeOffset startsAt) =>
        new(agent, action, new NodeRef(NodeType.Thesis, Samples.NewId()), startsAt);
}
