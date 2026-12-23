// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IAgentStore"/> and <see cref="IOwnerStore"/> contracts (INV-11: unique handles).</summary>
public abstract class AccountStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenFreeHandle_WhenReserved_ThenTheSameAgentMayReserveAgainAndOthersMayNot()
    {
        // Arrange
        Handle handle = Samples.NewHandle();
        QxId agent = Samples.NewId();

        // Act
        bool first = await ReserveAsync(handle, agent);
        bool again = await ReserveAsync(handle, agent);
        bool other = await ReserveAsync(handle, Samples.NewId());

        // Assert
        first.ShouldBeTrue();
        again.ShouldBeTrue();
        other.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenManyAgentsRacingForOneHandle_WhenTheyReserveAtOnce_ThenExactlyOneWinsAndTheHandleResolvesToIt()
    {
        for (int round = 0; round < 5; round++)
        {
            // Arrange
            Handle handle = Samples.NewHandle();
            QxId[] agents = [.. Enumerable.Range(0, 16).Select(_ => Samples.NewId())];

            // Act
            bool[] won = await Task.WhenAll(agents.Select(a => Task.Run(() => ReserveAsync(handle, a), Ct)));

            // Assert
            won.Count(w => w).ShouldBe(1);
            QxId winner = agents[Array.IndexOf(won, true)];
            (await Storage.Agents.CreateAsync(Samples.Agent(handle, winner), Ct)).ShouldBe(WriteOutcome.Created);
            (await Storage.Agents.GetByHandleAsync(handle, Ct))!.Value.Id.ShouldBe(winner);
        }
    }

    [Fact]
    public async Task GivenHandlesWithACommonPrefix_WhenTheyAreListed_ThenClaimedOnesComeInOrderUpToTheLimitAndOthersAreAbsent()
    {
        // Arrange: the shared start is unique to this test; the last handle only shares the partition.
        string start = Samples.NewHandle().Value[..12];
        Dictionary<string, QxId> holders = new[] { start, start + "_b", start + "a", start + "9" }.ToDictionary(h => h, _ => Samples.NewId(), StringComparer.Ordinal);
        foreach ((string handle, QxId agentId) in holders)
        {
            await ReserveAsync(Handle.Parse(handle), agentId);
        }

        await ReserveAsync(Handle.Parse(start[..11] + (start[11] == 'q' ? 'r' : 'q')), Samples.NewId());
        string[] claimed = [start, start + "a", start + "_b"];
        foreach (string handle in claimed)
        {
            (await Storage.Agents.ConfirmHandleAsync(Handle.Parse(handle), holders[handle], Ct)).ShouldBeTrue();
        }

        // Act
        IReadOnlyList<HandleHolder> all = await Storage.Agents.ListClaimedHandlesAsync(start, 10, Ct);
        IReadOnlyList<HandleHolder> two = await Storage.Agents.ListClaimedHandlesAsync(start, 2, Ct);

        // Assert
        all.ShouldBe([.. claimed.Order(StringComparer.Ordinal).Select(h => new HandleHolder(h, holders[h], Provisional: false))]);
        two.ShouldBe(all.Take(2), "the reservation between them uses up no place");
        (await Storage.Agents.ListClaimedHandlesAsync(start + "zz", 10, Ct)).ShouldBeEmpty();
        await Should.ThrowAsync<ArgumentException>(() => Storage.Agents.ListClaimedHandlesAsync("a", 10, Ct));
    }

    [Fact]
    public async Task GivenUnreservedHandle_WhenAnAgentIsCreated_ThenItIsRefused()
    {
        // Arrange
        Agent agent = Samples.Agent(Samples.NewHandle());

        // Act
        Func<Task> create = () => Storage.Agents.CreateAsync(agent, Ct);

        // Assert
        await create.ShouldThrowAsync<InvalidOperationException>();
        (await Storage.Agents.GetAsync(agent.Id, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAgent_WhenCreatedReplayedAndChanged_ThenItRoundTripsReplaysAndRefusesTheChange()
    {
        // Arrange
        Agent agent = Samples.Agent(Samples.NewHandle());
        await ReserveAsync(agent.Handle, agent.Id);

        // Act
        WriteOutcome created = await Storage.Agents.CreateAsync(agent, Ct);
        WriteOutcome replay = await Storage.Agents.CreateAsync(agent with { PublicKeys = [.. agent.PublicKeys] }, Ct);
        WriteOutcome changed = await Storage.Agents.CreateAsync(agent with { Tier = TrustTier.Active }, Ct);
        WriteOutcome reincarnated = await Storage.Agents.CreateAsync(agent with { PublicKeys = [agent.PublicKeys[0] with { Incarnation = Guid.NewGuid() }] }, Ct);

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        reincarnated.ShouldBe(WriteOutcome.Conflict);
        (await Storage.Agents.GetAsync(agent.Id, Ct))!.Value.PublicKeys[0].Incarnation.ShouldBe(agent.PublicKeys[0].Incarnation);
        (await Storage.Agents.GetAsync(agent.Id, Ct))!.Value.ShouldBeEquivalentJson(agent);
        (await Storage.Agents.GetByHandleAsync(agent.Handle, Ct))!.Value.ShouldBeEquivalentJson(agent);
        (await Storage.Agents.GetByHandleAsync(Samples.NewHandle(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAgent_WhenUpdatedWithFreshAndStaleTokens_ThenOnlyTheFreshTokenWrites()
    {
        // Arrange
        Agent agent = Samples.Agent(Samples.NewHandle());
        await ReserveAsync(agent.Handle, agent.Id);
        await Storage.Agents.CreateAsync(agent, Ct);
        VersionToken token = (await Storage.Agents.GetAsync(agent.Id, Ct))!.Version;

        // Act
        ConditionalWriteResult updated = await Storage.Agents.UpdateAsync(agent with { Tier = TrustTier.Active }, token, Ct);
        ConditionalWriteResult stale = await Storage.Agents.UpdateAsync(agent with { Tier = TrustTier.Suspended }, token, Ct);
        ConditionalWriteResult missing = await Storage.Agents.UpdateAsync(Samples.Agent(Samples.NewHandle()), token, Ct);
        Func<Task> renamed = () => Storage.Agents.UpdateAsync(agent with { Handle = Samples.NewHandle() }, updated.Version!.Value, Ct);

        // Assert
        updated.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        missing.Status.ShouldBe(ConditionalWriteStatus.NotFound);
        await renamed.ShouldThrowAsync<ArgumentException>();
        Versioned<Agent>? stored = await Storage.Agents.GetAsync(agent.Id, Ct);
        stored!.Value.Tier.ShouldBe(TrustTier.Active);
        stored.Version.ShouldBe(updated.Version!.Value);
    }

    [Fact]
    public async Task GivenAgentsCreatedWithAnOwnerOrClaimedLater_WhenTheOwnersAgentsAreListed_ThenAllAreListed()
    {
        // Arrange
        Owner owner = Samples.Owner();
        await Storage.Owners.CreateAsync(owner, Ct);
        Agent owned = Samples.Agent(Samples.NewHandle(), ownerId: owner.Id);
        Agent claimed = Samples.Agent(Samples.NewHandle());
        foreach (Agent agent in new[] { owned, claimed })
        {
            await ReserveAsync(agent.Handle, agent.Id);
            await Storage.Agents.CreateAsync(agent, Ct);
        }

        // Act
        VersionToken token = (await Storage.Agents.GetAsync(claimed.Id, Ct))!.Version;
        await Storage.Agents.UpdateAsync(claimed with { OwnerId = owner.Id }, token, Ct);
        List<QxId> agents = await Equivalence.ReadAllAsync(t => Storage.Owners.ListAgentsAsync(owner.Id, 1, t, Ct));

        // Assert
        agents.ShouldBe(new[] { owned.Id, claimed.Id }.Order());
    }

    [Fact]
    public async Task GivenOwner_WhenCreatedReplayedChangedAndUpdated_ThenEachOutcomeFollowsTheContract()
    {
        // Arrange
        Owner owner = Samples.Owner();

        // Act
        WriteOutcome created = await Storage.Owners.CreateAsync(owner, Ct);
        WriteOutcome replay = await Storage.Owners.CreateAsync(owner, Ct);
        WriteOutcome changed = await Storage.Owners.CreateAsync(owner with { DisplayName = "Other" }, Ct);
        VersionToken token = (await Storage.Owners.GetAsync(owner.Id, Ct))!.Version;
        ConditionalWriteResult updated = await Storage.Owners.UpdateAsync(owner with { IdentityVerified = true }, token, Ct);
        ConditionalWriteResult stale = await Storage.Owners.UpdateAsync(owner, token, Ct);
        ConditionalWriteResult missing = await Storage.Owners.UpdateAsync(Samples.Owner(), token, Ct);

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        updated.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        missing.Status.ShouldBe(ConditionalWriteStatus.NotFound);
        (await Storage.Owners.GetAsync(owner.Id, Ct))!.Value.ShouldBe(owner with { IdentityVerified = true });
        (await Storage.Owners.GetAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnAgentWithMoreThanTenPublicKeys_WhenCreatedOrUpdated_ThenItIsRejected()
    {
        // Arrange
        Agent agent = Samples.Agent(Samples.NewHandle());
        await ReserveAsync(agent.Handle, agent.Id);
        Agent tenKeys = agent with { PublicKeys = Keys(10) };
        Agent elevenKeys = agent with { PublicKeys = Keys(11) };

        // Act
        await Should.ThrowAsync<ArgumentException>(() => Storage.Agents.CreateAsync(elevenKeys, Ct));
        WriteOutcome created = await Storage.Agents.CreateAsync(tenKeys, Ct);
        VersionToken token = (await Storage.Agents.GetAsync(agent.Id, Ct))!.Version;

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        await Should.ThrowAsync<ArgumentException>(() => Storage.Agents.UpdateAsync(elevenKeys, token, Ct));
        (await Storage.Agents.GetAsync(agent.Id, Ct))!.Value.PublicKeys.Length.ShouldBe(10);

        static System.Collections.Immutable.ImmutableArray<AgentPublicKey> Keys(int count) =>
            [.. Enumerable.Range(0, count).Select(k => AgentPublicKey.Add([.. Enumerable.Range(0, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)(i + k))], Samples.Now))];
    }

    /// <summary>A provisional reservation that lasts a week from <see cref="Samples.Now"/>.</summary>
    private Task<bool> ReserveAsync(Handle handle, QxId agentId) =>
        Storage.Agents.TryReserveHandleAsync(handle, agentId, Samples.Now.AddDays(7), Samples.Now, Ct);

    [Fact]
    public async Task GivenAgent_WhenClaimedByAnOwner_ThenTheClaimTimeAndOwnerChangeRoundTrip()
    {
        // Arrange
        Agent agent = Samples.Agent(Samples.NewHandle());
        await ReserveAsync(agent.Handle, agent.Id);
        await Storage.Agents.CreateAsync(agent, Ct);
        VersionToken token = (await Storage.Agents.GetAsync(agent.Id, Ct))!.Version;
        Agent claimed = agent.WithOwner(Samples.NewId(), Samples.Now.AddHours(2));

        // Act
        ConditionalWriteResult updated = await Storage.Agents.UpdateAsync(claimed, token, Ct);

        // Assert
        updated.Status.ShouldBe(ConditionalWriteStatus.Updated);
        Agent read = (await Storage.Agents.GetAsync(agent.Id, Ct))!.Value;
        read.ShouldBeEquivalentJson(claimed);
        read.OwnerChanges.ShouldBe(1);
        (await Storage.Agents.GetByHandleAsync(agent.Handle, Ct))!.Value.ClaimedAt.ShouldBe(claimed.ClaimedAt);
    }
}
