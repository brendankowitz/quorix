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
        Dictionary<int, (QxId Agent, string Token)> byStripe = [];
        ((QxId Agent, string Token) Revoked, (QxId Agent, string Token) Kept)? pair = null;
        for (int i = 1; pair is null; i++)
        {
            QxId agent = QxId.Create(Now, 1, i);
            string issued = (await issuer.IssueAsync(agent, Key, AccessScopes.Read, "https://api.test", Ct))!.Value.Token;
            int stripe = (int)((uint)AccessTokens.Hash(issued).GetHashCode() % 64);
            if (!byStripe.TryAdd(stripe, (agent, issued)))
            {
                pair = (byStripe[stripe], (agent, issued));
            }
        }

        ((QxId Agent, string Token) revokedOne, (QxId Agent, string Token) kept) = pair.Value;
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

    /// <summary>Holds the first read of one hash, after it has read the store, until released.</summary>
    private sealed class GatedTokenStore(IAccessTokenStore inner) : IAccessTokenStore
    {
        private readonly TaskCompletionSource _read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ContentHash? _held;
        private int _reads;

        public Task Read => _read.Task;

        public int Reads => Volatile.Read(ref _reads);

        public Task<AccessTokenRecord?> Hold(ContentHash hash, Func<Task<AccessTokenRecord?>> lookup)
        {
            _held = hash;
            return Task.Run(lookup);
        }

        public void Release() => _release.TrySetResult();

        public async Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken)
        {
            AccessTokenRecord? record = await inner.GetAsync(agentId, tokenHash, cancellationToken);
            if (tokenHash == _held && Interlocked.Increment(ref _reads) == 1)
            {
                _read.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken);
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
