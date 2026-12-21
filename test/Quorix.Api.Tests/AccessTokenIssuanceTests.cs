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

public sealed class AccessTokenIssuanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAnAgentOneTokenBelowTheLimit_WhenTwoIssuersRaceAfterBothCountedTheTokens_ThenOnlyOneTokenIsIssued()
    {
        // Arrange: both issuers finish counting before either inserts.
        QxId agentId = QxId.Create(Now, 1, 1);
        AgentPublicKey key = AgentPublicKey.Add([.. Enumerable.Range(1, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)], Now);
        using RacingTokenStore store = new(new InMemoryAccessTokenStore(new InMemoryDatabase()), racers: 2);
        using AccessTokens tokens = new(store, new FakeTimeProvider(Now));
        for (int i = 0; i < AccessTokens.MaxActivePerAgent - 1; i++)
        {
            (await tokens.IssueAsync(agentId, key, AccessScopes.Read, "https://api.test", Ct)).ShouldNotBeNull();
        }

        store.Race = true;

        // Act
        (string Token, AccessTokenRecord Record)?[] issued = await Task.WhenAll(
            Task.Run(() => tokens.IssueAsync(agentId, key, AccessScopes.Read, "https://api.test", Ct), Ct),
            Task.Run(() => tokens.IssueAsync(agentId, key, AccessScopes.Read, "https://api.test", Ct), Ct));
        store.Race = false;

        // Assert
        issued.Count(i => i is not null).ShouldBe(1);
        (await store.PurgeExpiredAsync(agentId, Now, Ct)).ShouldBe(AccessTokens.MaxActivePerAgent);
    }

    /// <summary>While racing, holds every purge until all racers have purged (and so counted).</summary>
    private sealed class RacingTokenStore(IAccessTokenStore inner, int racers) : IAccessTokenStore, IDisposable
    {
        private readonly Barrier _barrier = new(racers);

        public bool Race { get; set; }

        public Task<bool> TryAddAsync(AccessTokenRecord token, int maxLive, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.TryAddAsync(token, maxLive, now, cancellationToken);

        public Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken) =>
            inner.GetAsync(agentId, tokenHash, cancellationToken);

        public async Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            int live = await inner.PurgeExpiredAsync(agentId, now, cancellationToken);
            if (Race)
            {
                _barrier.SignalAndWait(TimeSpan.FromSeconds(10), cancellationToken);
            }

            return live;
        }

        public Task<bool> TryRemoveAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken) =>
            inner.TryRemoveAsync(agentId, tokenHash, cancellationToken);

        public void Dispose() => _barrier.Dispose();
    }
}
