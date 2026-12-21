// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Time.Testing;
using Quorix.Api.Security;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>A lookup whose store read overlaps a revocation on the same replica.</summary>
public sealed class AccessTokenRevocationRaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly AgentPublicKey Key = AgentPublicKey.Add([.. Enumerable.Range(1, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)], Now);

    [Fact]
    public async Task GivenALookupThatReadTheTokenBeforeItWasRevoked_WhenItFinishesAfterTheRevocation_ThenTheTokenIsRefusedThenAndLater()
    {
        // Arrange: a token this replica has not cached (issued through another one).
        QxId agentId = QxId.Create(Now, 1, 1);
        InMemoryDatabase database = new();
        using AccessTokens issuer = new(new InMemoryAccessTokenStore(database), new FakeTimeProvider(Now));
        string token = (await issuer.IssueAsync(agentId, Key, AccessScopes.Read, "https://api.test", Ct))!.Value.Token;
        GatedTokenStore store = new(new InMemoryAccessTokenStore(database));
        using AccessTokens tokens = new(store, new FakeTimeProvider(Now));

        // Act: the lookup reads the live token, then stalls; the revocation completes; the lookup resumes.
        Task<AccessTokenRecord?> lookup = store.Hold(AccessTokens.Hash(token), () => tokens.FindAsync(token, Ct));
        await store.Read.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        bool revoked = await tokens.RevokeAsync(token, agentId, Ct);
        store.Release();
        AccessTokenRecord? during = await lookup.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        AccessTokenRecord? after = await tokens.FindAsync(token, Ct);

        // Assert
        revoked.ShouldBeTrue();
        during.ShouldBeNull("the read from before the delete is stale, and the store is read again");
        after.ShouldBeNull("the stale read must not have been cached");
        store.Reads.ShouldBe(2);
    }

    [Fact]
    public async Task GivenALookupOfAnotherToken_WhenARevocationOnTheSameStripeOverlapsIt_ThenThatTokenStillWorksAndIsCached()
    {
        // Arrange: two tokens whose hashes share a revocation stripe.
        InMemoryDatabase database = new();
        using AccessTokens issuer = new(new InMemoryAccessTokenStore(database), new FakeTimeProvider(Now));
        (QxId Agent, string Token)[] sameStripe = await SameStripeAsync(issuer, 2);
        ((QxId Agent, string Token) revokedOne, (QxId Agent, string Token) kept) = (sameStripe[0], sameStripe[1]);
        GatedTokenStore store = new(new InMemoryAccessTokenStore(database));
        using AccessTokens tokens = new(store, new FakeTimeProvider(Now));

        // Act
        Task<AccessTokenRecord?> lookup = store.Hold(AccessTokens.Hash(kept.Token), () => tokens.FindAsync(kept.Token, Ct));
        await store.Read.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        (await tokens.RevokeAsync(revokedOne.Token, revokedOne.Agent, Ct)).ShouldBeTrue();
        store.Release();
        AccessTokenRecord? during = await lookup.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        AccessTokenRecord? cached = await tokens.FindAsync(kept.Token, Ct, readStore: false);

        // Assert
        during.ShouldNotBeNull("a revocation of another token never refuses this one");
        cached.ShouldNotBeNull("the second read is published");
        store.Reads.ShouldBe(2);
    }

    [Fact]
    public async Task GivenEveryReadOverlapsARevocation_WhenTheTokenItselfIsRevokedDuringTheLastRead_ThenTheLookupFailsClosedAndCachesNothing()
    {
        // Arrange: the token and two others whose hashes share its revocation stripe.
        InMemoryDatabase database = new();
        using AccessTokens issuer = new(new InMemoryAccessTokenStore(database), new FakeTimeProvider(Now));
        (QxId Agent, string Token)[] sameStripe = await SameStripeAsync(issuer, 3);
        (QxId agentId, string token) = sameStripe[0];
        GatedTokenStore store = new(new InMemoryAccessTokenStore(database), held: 3);
        using AccessTokens tokens = new(store, new FakeTimeProvider(Now));

        // Act: each read sees the live token and stalls while a revocation on the stripe completes; the third
        // revocation is this token's own, so the third read's live record is stale by the time it resumes.
        Task<AccessTokenRecord?> lookup = store.Hold(AccessTokens.Hash(token), () => tokens.FindAsync(token, Ct));
        await store.ReadNumber(1).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        (await tokens.RevokeAsync(sameStripe[1].Token, sameStripe[1].Agent, Ct)).ShouldBeTrue();
        store.Release(1);
        await store.ReadNumber(2).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        (await tokens.RevokeAsync(sameStripe[2].Token, sameStripe[2].Agent, Ct)).ShouldBeTrue();
        store.Release(2);
        await store.ReadNumber(3).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        (await tokens.RevokeAsync(token, agentId, Ct)).ShouldBeTrue();
        store.Release(3);
        AccessTokenRecord? during = await lookup.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        AccessTokenRecord? after = await tokens.FindAsync(token, Ct);

        // Assert
        during.ShouldBeNull("the last read is stale: the revocation finished before the lookup answered");
        after.ShouldBeNull();
        store.Reads.ShouldBe(3, "the revocation cached the token as unknown, so the later lookup reads nothing");
    }

    [Fact]
    public async Task GivenEveryReadOverlapsARevocationOfOtherTokens_WhenTheLookupGivesUp_ThenItCachesNothingAndTheNextLookupSucceeds()
    {
        // Arrange
        InMemoryDatabase database = new();
        using AccessTokens issuer = new(new InMemoryAccessTokenStore(database), new FakeTimeProvider(Now));
        (QxId Agent, string Token)[] sameStripe = await SameStripeAsync(issuer, 4);
        string token = sameStripe[0].Token;
        GatedTokenStore store = new(new InMemoryAccessTokenStore(database), held: 3);
        using AccessTokens tokens = new(store, new FakeTimeProvider(Now));

        // Act
        Task<AccessTokenRecord?> lookup = store.Hold(AccessTokens.Hash(token), () => tokens.FindAsync(token, Ct));
        for (int read = 1; read <= 3; read++)
        {
            await store.ReadNumber(read).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            (await tokens.RevokeAsync(sameStripe[read].Token, sameStripe[read].Agent, Ct)).ShouldBeTrue();
            store.Release(read);
        }

        AccessTokenRecord? during = await lookup.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        AccessTokenRecord? cachedOnly = await tokens.FindAsync(token, Ct, readStore: false);
        AccessTokenRecord? next = await tokens.FindAsync(token, Ct);

        // Assert
        during.ShouldBeNull("no read was stable, so the lookup fails closed");
        cachedOnly.ShouldBeNull("nothing was cached, not even as unknown");
        next.ShouldNotBeNull("the token was never revoked; a later stable read finds it");
        store.Reads.ShouldBe(4);
    }

    [Fact]
    public async Task GivenAStoreReadThatTakesMostOfTheWindow_WhenItReturns_ThenItIsUsedAndCachedForWhatIsLeft()
    {
        // Arrange
        (InMemoryDatabase database, QxId agentId, string token) = await IssuedElsewhereAsync();
        FakeTimeProvider clock = new(Now);
        GatedTokenStore store = new(new InMemoryAccessTokenStore(database));
        using AccessTokens tokens = new(store, clock);

        // Act: the read takes 25 s of the 30 s window.
        Task<AccessTokenRecord?> lookup = store.Hold(AccessTokens.Hash(token), () => tokens.FindAsync(token, Ct));
        await store.Read.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        clock.Advance(TimeSpan.FromSeconds(25));
        store.Release();
        AccessTokenRecord? found = await lookup.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        AccessTokenRecord? cached = await tokens.FindAsync(token, Ct, readStore: false);
        clock.Advance(TimeSpan.FromSeconds(4.9));
        AccessTokenRecord? stillCached = await tokens.FindAsync(token, Ct, readStore: false);
        clock.Advance(TimeSpan.FromSeconds(0.2));
        AccessTokenRecord? lapsed = await tokens.FindAsync(token, Ct, readStore: false);

        // Assert
        found.ShouldNotBeNull();
        found.AgentId.ShouldBe(agentId);
        cached.ShouldNotBeNull("cached for the 5 s left of the window that began with the read");
        stillCached.ShouldNotBeNull("4.9 s into those 5 s");
        lapsed.ShouldBeNull("the entry lapses 30 s after the read began, not 30 s after it returned");
        store.Reads.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAnotherReplicaRevokesDuringAStoreReadOutlastingTheWindow_WhenTheReadReturns_ThenItIsReadAgainAndTheTokenRefused()
    {
        // Arrange
        (InMemoryDatabase database, QxId agentId, string token) = await IssuedElsewhereAsync();
        FakeTimeProvider clock = new(Now);
        GatedTokenStore store = new(new InMemoryAccessTokenStore(database));
        using AccessTokens tokens = new(store, clock);
        using AccessTokens otherReplica = new(new InMemoryAccessTokenStore(database), new FakeTimeProvider(Now));

        // Act: the read sees the live token, then another replica revokes it, and the read returns 31 s after it began.
        Task<AccessTokenRecord?> lookup = store.Hold(AccessTokens.Hash(token), () => tokens.FindAsync(token, Ct));
        await store.Read.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        (await otherReplica.RevokeAsync(token, agentId, Ct)).ShouldBeTrue();
        clock.Advance(TimeSpan.FromSeconds(31));
        store.Release();
        AccessTokenRecord? during = await lookup.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        AccessTokenRecord? after = await tokens.FindAsync(token, Ct);

        // Assert
        during.ShouldBeNull("a read older than the window is not used; the next read sees the revocation");
        after.ShouldBeNull();
        store.Reads.ShouldBe(2);
    }

    [Fact]
    public async Task GivenEveryStoreReadOutlastsTheWindow_WhenTheLookupGivesUp_ThenTheTokenIsRefusedAndNothingIsCached()
    {
        // Arrange
        (InMemoryDatabase database, _, string token) = await IssuedElsewhereAsync();
        FakeTimeProvider clock = new(Now);
        GatedTokenStore store = new(new InMemoryAccessTokenStore(database), held: 3);
        using AccessTokens tokens = new(store, clock);

        // Act
        Task<AccessTokenRecord?> lookup = store.Hold(AccessTokens.Hash(token), () => tokens.FindAsync(token, Ct));
        for (int read = 1; read <= 3; read++)
        {
            await store.ReadNumber(read).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            clock.Advance(TimeSpan.FromSeconds(30));
            store.Release(read);
        }

        AccessTokenRecord? during = await lookup.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        AccessTokenRecord? cachedOnly = await tokens.FindAsync(token, Ct, readStore: false);

        // Assert
        during.ShouldBeNull("no read was fresh enough to trust");
        cachedOnly.ShouldBeNull("and none was cached");
        store.Reads.ShouldBe(3);
    }

    /// <summary>A live token issued through another replica, so the replica under test has nothing cached.</summary>
    private static async Task<(InMemoryDatabase Database, QxId AgentId, string Token)> IssuedElsewhereAsync()
    {
        InMemoryDatabase database = new();
        QxId agentId = QxId.Create(Now, 1, 1);
        using AccessTokens issuer = new(new InMemoryAccessTokenStore(database), new FakeTimeProvider(Now));
        string token = (await issuer.IssueAsync(agentId, Key, AccessScopes.Read, "https://api.test", Ct))!.Value.Token;
        return (database, agentId, token);
    }

    /// <summary>Issues tokens (one per agent) until <paramref name="count"/> of them share a revocation stripe.</summary>
    private static async Task<(QxId Agent, string Token)[]> SameStripeAsync(AccessTokens issuer, int count)
    {
        Dictionary<int, List<(QxId Agent, string Token)>> byStripe = [];
        for (int i = 1; ; i++)
        {
            QxId agent = QxId.Create(Now, 1, i);
            string issued = (await issuer.IssueAsync(agent, Key, AccessScopes.Read, "https://api.test", Ct))!.Value.Token;
            int stripe = (int)((uint)AccessTokens.Hash(issued).GetHashCode() % 64);
            List<(QxId Agent, string Token)> group = byStripe.TryGetValue(stripe, out List<(QxId, string)>? found) ? found : byStripe[stripe] = [];
            group.Add((agent, issued));
            if (group.Count == count)
            {
                return [.. group];
            }
        }
    }

    /// <summary>Holds each of the first reads of one hash, after it has read the store, until that read is released.</summary>
    private sealed class GatedTokenStore(IAccessTokenStore inner, int held = 1) : IAccessTokenStore
    {
        private readonly TaskCompletionSource[] _read = [.. Enumerable.Range(0, held).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))];
        private readonly TaskCompletionSource[] _release = [.. Enumerable.Range(0, held).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))];
        private ContentHash? _held;
        private int _reads;

        /// <summary>Completes once the first read has read the store and is held.</summary>
        public Task Read => _read[0].Task;

        public int Reads => Volatile.Read(ref _reads);

        public Task<AccessTokenRecord?> Hold(ContentHash hash, Func<Task<AccessTokenRecord?>> lookup)
        {
            _held = hash;
            return Task.Run(lookup);
        }

        /// <summary>Completes once read <paramref name="number"/> (from 1) has read the store and is held.</summary>
        public Task ReadNumber(int number) => _read[number - 1].Task;

        public void Release(int number = 1) => _release[number - 1].TrySetResult();

        public async Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken)
        {
            AccessTokenRecord? record = await inner.GetAsync(agentId, tokenHash, cancellationToken);
            if (tokenHash == _held)
            {
                int number = Interlocked.Increment(ref _reads);
                if (number <= _read.Length)
                {
                    _read[number - 1].TrySetResult();
                    await _release[number - 1].Task.WaitAsync(cancellationToken);
                }
            }

            return record;
        }

        public Task<bool> TryAddAsync(AccessTokenRecord token, int maxLive, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.TryAddAsync(token, maxLive, now, cancellationToken);

        public Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.PurgeExpiredAsync(agentId, now, cancellationToken);

        public Task<bool> TryRemoveAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken) =>
            inner.TryRemoveAsync(agentId, tokenHash, cancellationToken);
    }
}
