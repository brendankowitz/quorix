// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The agent's append-only retrospective log (<see cref="IThesisStore.ListRetrospectiveLogAsync"/>): one entry per
/// trigger, in key order, kept when the retrospective is published, and paged with tokens bound to the agent's log.
/// </summary>
public abstract class RetrospectiveLogContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly DateTimeOffset Through = new(9000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly string FromStart = RetrospectiveLogEntry.KeyFrom(DateTimeOffset.UnixEpoch);

    private IThesisStore Store => Storage.Theses;

    [Fact]
    public async Task GivenTriggersProjectedAndReplayed_WhenTheLogIsRead_ThenEachTriggerIsLoggedOnceInKeyOrder()
    {
        // Arrange: an expiry, an exit and a kill, then the publish, the exit and the verdict delivered again.
        Thesis thesis = Samples.Thesis() with { ExpiresAt = Samples.Now.AddDays(1) };
        ClaimResolution kill = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(3), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Store.RecordExitAsync(thesis.Ref, Samples.Now.AddDays(2), Ct);
        await Store.TryRecordResolutionAsync(kill, Ct);

        // Act
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Store.RecordExitAsync(thesis.Ref, Samples.Now.AddDays(2), Ct);
        await Store.TryRecordResolutionAsync(kill, Ct);
        List<RetrospectiveLogEntry> log = await ReadAsync(thesis.AgentId, 1, Ct);

        // Assert
        log.Select(e => (e.Thesis, e.Trigger, e.At)).OrderBy(e => e.Trigger).ShouldBe(
        [
            (thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt),
            (thesis.Ref, RetroTrigger.KillCriterionMet, kill.ResolvedAt),
            (thesis.Ref, RetroTrigger.Exit, Samples.Now.AddDays(2)),
        ]);
        log.Select(e => e.Key).ShouldBe(log.Select(e => e.Key).Order(StringComparer.Ordinal), "the log is listed in key order");
        log.ShouldAllBe(e => e.LoggedAt >= e.At, "no entry is dated before its trigger");
    }

    [Fact]
    public async Task GivenRetrospectivesPublishedWhileTheLogIsPaged_WhenTheReadContinues_ThenNoEntryIsLostAndEntriesAreRetained()
    {
        // Arrange: three expired versions, read one entry a page; after the first page a retrospective is filed for
        // the version read and another version's position is closed (dated ahead, so its entry sorts after the cursor).
        QxId agent = Samples.NewId();
        Thesis[] theses = [.. Enumerable.Range(1, 3).Select(day => Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(day) })];
        foreach (Thesis thesis in theses)
        {
            await Store.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
        }

        Page<RetrospectiveLogEntry> page = await Store.ListRetrospectiveLogAsync(agent, FromStart, Through, 1, null, Ct);
        List<RetrospectiveLogEntry> read = [.. page.Items];
        VersionRef reviewed = read.Single().Thesis;
        await Storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(reviewed, agent), Samples.Hash("r"), Ct);
        Thesis exited = theses.Last(t => t.Ref != reviewed);
        await Store.RecordExitAsync(exited.Ref, DateTimeOffset.UtcNow.AddDays(1), Ct);

        // Act
        for (int pages = 0; page.ContinuationToken is not null && pages < 20; pages++)
        {
            page = await Store.ListRetrospectiveLogAsync(agent, FromStart, Through, 1, page.ContinuationToken, Ct);
            read.AddRange(page.Items);
        }

        List<RetrospectiveLogEntry> again = await ReadAsync(agent, 2, Ct);

        // Assert
        read.Select(e => (e.Thesis, e.Trigger)).ShouldBe(
            [.. theses.Select(t => (t.Ref, RetroTrigger.Expiry)), (exited.Ref, RetroTrigger.Exit)],
            ignoreOrder: true,
            "every entry once, and the entry logged during the read after those before it");
        read[^1].Trigger.ShouldBe(RetroTrigger.Exit);
        again.ShouldBe(read, "a filed retrospective removes nothing from the log");
    }

    [Fact]
    public async Task GivenTheLogIsReadUpToATime_WhenEntriesWereLoggedLater_ThenTheyAreLeftOut()
    {
        // Arrange
        Thesis thesis = Samples.Thesis() with { ExpiresAt = Samples.Now.AddDays(1) };
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        RetrospectiveLogEntry entry = (await ReadAsync(thesis.AgentId, 5, Ct)).Single();

        // Act
        Page<RetrospectiveLogEntry> before = await Store.ListRetrospectiveLogAsync(thesis.AgentId, FromStart, entry.LoggedAt.AddTicks(-1), 5, null, Ct);
        Page<RetrospectiveLogEntry> from = await Store.ListRetrospectiveLogAsync(thesis.AgentId, RetrospectiveLogEntry.KeyAfter(entry.LoggedAt, thesis.Ref), Through, 5, null, Ct);
        Page<RetrospectiveLogEntry> at = await Store.ListRetrospectiveLogAsync(thesis.AgentId, entry.Key, entry.LoggedAt, 5, null, Ct);

        // Assert
        before.Items.ShouldBeEmpty();
        from.Items.ShouldBeEmpty("a key after the entry starts past it");
        at.Items.ShouldBe([entry]);
    }

    [Fact]
    public async Task GivenATokenFromAnotherAgentsLog_WhenTheLogIsRead_ThenItIsRefused()
    {
        // Arrange
        QxId agent = Samples.NewId();
        foreach (int day in new[] { 1, 2 })
        {
            Thesis thesis = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(day) };
            await Store.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
        }

        Page<RetrospectiveLogEntry> first = await Store.ListRetrospectiveLogAsync(agent, FromStart, Through, 1, null, Ct);

        // Act
        Func<Task> other = () => Store.ListRetrospectiveLogAsync(Samples.NewId(), FromStart, Through, 1, first.ContinuationToken, Ct);

        // Assert
        first.ContinuationToken.ShouldNotBeNull();
        await other.ShouldThrowAsync<ArgumentException>();
    }

    private async Task<List<RetrospectiveLogEntry>> ReadAsync(QxId agent, int limit, CancellationToken cancellationToken)
    {
        List<RetrospectiveLogEntry> all = [];
        string? token = null;
        int pages = 0;
        do
        {
            Page<RetrospectiveLogEntry> page = await Store.ListRetrospectiveLogAsync(agent, FromStart, Through, limit, token, cancellationToken);
            all.AddRange(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null && ++pages < 50);

        return all;
    }
}
