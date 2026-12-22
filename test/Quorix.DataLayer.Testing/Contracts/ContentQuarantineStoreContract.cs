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
        Page<ContentQuarantinePointer> olderOnly = await Storage.ContentQuarantines.ListSinceAsync(agent, now.AddDays(-30), 10, null, Ct, newer.ActionId);
        olderOnly.Items.ShouldHaveSingleItem().ActionId.ShouldBe(older.ActionId);
    }

    [Fact]
    public async Task GivenAnActionIdOlderThanItsStart_WhenListedAtTheWindowEdge_ThenTheStoredStartDecides()
    {
        QxId agent = Samples.NewId();
        DateTimeOffset edge = DateTimeOffset.UtcNow.AddDays(-30);
        ContentQuarantinePointer inside = Pointer(agent, QxId.MinAt(edge.AddMinutes(-30)), edge);
        ContentQuarantinePointer outside = Pointer(agent, QxId.MinAt(edge.AddMinutes(-10)), edge.AddTicks(-1));

        await Storage.ContentQuarantines.TryAddAsync(inside, Ct);
        await Storage.ContentQuarantines.TryAddAsync(outside, Ct);
        Page<ContentQuarantinePointer> listed = await Storage.ContentQuarantines.ListSinceAsync(agent, edge, 10, null, Ct);

        listed.Items.ShouldHaveSingleItem().ActionId.ShouldBe(inside.ActionId);
    }

    private static ContentQuarantinePointer Pointer(QxId agent, QxId action, DateTimeOffset startsAt) =>
        new(agent, action, new NodeRef(NodeType.Thesis, Samples.NewId()), startsAt);
}
