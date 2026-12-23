// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Tests.Fakes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>The agents directory rebuild: what it inserts, that it repeats safely, and its bounds and failures.</summary>
public sealed class RebuildAgentListTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAgentsClaimedBeforeTheDirectoryExisted_WhenTheRebuildRunsTwice_ThenEachClaimedOneIsListedOnce()
    {
        // Arrange: one claimed, one banned, one no owner has claimed, and a reservation whose agent was never stored.
        using TestHost host = new();
        (QxId claimed, _) = await host.SeedAgentAsync();
        (QxId banned, _) = await host.SeedAgentAsync(TrustTier.Banned);
        (QxId unclaimed, _) = await host.SeedAgentAsync();
        Versioned<Agent> stored = (await host.Agents.GetAsync(unclaimed, Ct))!;
        await host.Agents.UpdateAsync(stored.Value with { OwnerId = null }, stored.Version, Ct);
        await host.Agents.TryReserveHandleAsync(Handle.Parse("reserved_only"), TestHost.NewId(), host.Time.GetUtcNow(), host.Time.GetUtcNow(), Ct);

        // Act
        JobRun first = (await host.SendAsync(new RebuildAgentList())).Value;
        JobRun second = (await host.SendAsync(new RebuildAgentList())).Value;

        // Assert: the banned agent has a row, so a lifted ban needs no write; the read hides it.
        (first.Finished, second.Finished).ShouldBe((true, true));
        (await ListedAsync(host)).ShouldBe([claimed, banned], ignoreOrder: true);
    }

    [Fact]
    public async Task GivenMoreAgentsThanOneRunLooksAt_WhenTheRebuildIsStartedAgain_ThenItResumesAndFinishes()
    {
        using TestHost host = new();
        for (int i = 0; i < RebuildAgentListHandler.MaxPerRun + 1; i++)
        {
            await host.SeedAgentAsync(acknowledged: false);
        }

        JobRun first = (await host.SendAsync(new RebuildAgentList())).Value;
        JobRun second = (await host.SendAsync(new RebuildAgentList())).Value;

        first.ShouldBe(new JobRun(RebuildAgentListHandler.MaxPerRun, false));
        second.ShouldBe(new JobRun(1, true));
        (await ListedAsync(host)).Count.ShouldBe(RebuildAgentListHandler.MaxPerRun + 1);
    }

    [Fact]
    public async Task GivenEmptyListingPages_WhenTheRebuildRuns_ThenItStopsAtThePageBudgetAndResumes()
    {
        using TestHost host = new();
        (QxId agent, _) = await host.SeedAgentAsync();
        host.Agents.EmptyHolderPages = RebuildAgentListHandler.MaxPagesPerRun + 3;

        JobRun first = (await host.SendAsync(new RebuildAgentList())).Value;
        int reads = host.Agents.HolderListings;
        JobRun second = (await host.SendAsync(new RebuildAgentList())).Value;

        first.Finished.ShouldBeFalse();
        reads.ShouldBe(RebuildAgentListHandler.MaxPagesPerRun);
        second.Finished.ShouldBeTrue();
        (await ListedAsync(host)).ShouldBe([agent]);
    }

    [Fact]
    public async Task GivenAnAgentThatFailsOnItsOwnData_WhenTheRebuildRuns_ThenItIsLoggedAndTheRestIsListed()
    {
        CapturingLogger<RebuildAgentListHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildAgentListHandler>>());
        (QxId damaged, _) = await host.SeedAgentAsync();
        (QxId sound, _) = await host.SeedAgentAsync();
        host.Agents.FailReadOf = (damaged, new InvalidDataException("The row is malformed."));

        JobRun run = (await host.SendAsync(new RebuildAgentList())).Value;

        run.Finished.ShouldBeTrue();
        (await ListedAsync(host)).ShouldBe([sound]);
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, 3073));
        message.ShouldContain(new NodeRef(NodeType.Agent, damaged).ToString());
    }

    [Fact]
    public async Task GivenAHandleRowThatNamesNoAgent_WhenTheRebuildRuns_ThenItIsLoggedAndTheRestIsListed()
    {
        CapturingLogger<RebuildAgentListHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildAgentListHandler>>());
        (QxId damaged, _) = await host.SeedAgentAsync();
        (QxId sound, _) = await host.SeedAgentAsync();
        string handle = host.Agents.All.Single(a => a.Id == damaged).Handle.Value;
        host.Agents.DamagedHandle = handle;

        JobRun run = (await host.SendAsync(new RebuildAgentList())).Value;

        run.ShouldBe(new JobRun(2, true));
        (await ListedAsync(host)).ShouldBe([sound]);
        (LogLevel level, EventId eventId, string message) = logger.Entries.ShouldHaveSingleItem();
        (level, eventId.Id).ShouldBe((LogLevel.Error, 3075));
        message.ShouldContain(handle);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task GivenAHandleWhoseAgentHasNoProfile_WhenTheRebuildRuns_ThenOnlyAConfirmedOneIsLoggedAsDamage(bool confirmed, int logged)
    {
        CapturingLogger<RebuildAgentListHandler> logger = new();
        using TestHost host = new(builder => builder.RegisterInstance(logger).As<ILogger<RebuildAgentListHandler>>());
        (QxId sound, _) = await host.SeedAgentAsync();
        Handle handle = Handle.Parse("no_profile");
        QxId missing = TestHost.NewId();
        await host.Agents.TryReserveHandleAsync(handle, missing, host.Time.GetUtcNow(), host.Time.GetUtcNow(), Ct);
        if (confirmed)
        {
            (await host.Agents.ConfirmHandleAsync(handle, missing, Ct)).ShouldBeTrue();
        }

        JobRun run = (await host.SendAsync(new RebuildAgentList())).Value;

        run.ShouldBe(new JobRun(2, true));
        (await ListedAsync(host)).ShouldBe([sound]);
        logger.Entries.Count.ShouldBe(logged);
        logger.Entries.ShouldAllBe(e => e.EventId.Id == 3075 && e.Message.Contains(handle.Value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAStorageFaultPartWay_WhenTheRebuildIsStartedAgain_ThenItGoesOnFromThePageItStoppedOn()
    {
        using TestHost host = new();
        List<QxId> agents = [];
        for (int i = 0; i < 60; i++)
        {
            agents.Add((await host.SeedAgentAsync(acknowledged: false)).AgentId);
        }

        // Handles sort as text, so take the last one: it is on the second page of 50.
        QxId last = host.Agents.All.OrderBy(a => a.Handle.Value, StringComparer.Ordinal).Last().Id;
        host.Agents.FailReadOf = (last, new IOException("Storage is unavailable."));
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new RebuildAgentList()));
        host.Agents.FailReadOf = null;

        JobRun run = (await host.SendAsync(new RebuildAgentList())).Value;

        run.ShouldBe(new JobRun(10, true));
        (await ListedAsync(host)).ShouldBe(agents, ignoreOrder: true);
    }

    private static async Task<IReadOnlyList<QxId>> ListedAsync(TestHost host) => (await host.AgentList.ListAsync(1_000, null, Ct)).Items;
}
