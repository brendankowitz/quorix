// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The <see cref="IHashKeyStore"/> contract: one key per purpose, stored first-come and never replaced. A purpose's key
/// may already be stored by an earlier test sharing the storage, so tests on the shared store check only what holds
/// either way, and the tests of first insertion use storage of their own (<see cref="CreateIsolatedAsync"/>).
/// </summary>
public abstract class HashKeyStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private IHashKeyStore Store => Storage.HashKeys;

    private static byte[] Candidate() => RandomNumberGenerator.GetBytes(IHashKeyStore.KeyLength);

    /// <summary>
    /// Hash-key storage of the test's own, empty and shared with no other test (the harness's is shared, and its
    /// <see cref="HashKeyPurpose.FeedbackNetwork"/> key may already be stored). Removed when disposed.
    /// </summary>
    protected abstract Task<IsolatedHashKeys> CreateIsolatedAsync();

    [Fact]
    public async Task GivenAStoredKey_WhenAnotherCandidateIsOffered_ThenTheStoredKeyIsReturnedAndKept()
    {
        // Arrange
        byte[] first = await Store.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, Candidate(), Ct);
        byte[] offered = Candidate();

        // Act
        byte[] second = await Store.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, offered, Ct);
        byte[] third = await Store.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, Candidate(), Ct);

        // Assert
        first.Length.ShouldBe(IHashKeyStore.KeyLength);
        second.ShouldBe(first);
        third.ShouldBe(first);
        second.ShouldNotBe(offered, "a later candidate never replaces the stored key");
    }

    [Fact]
    public async Task GivenAnEmptyStoreAndConcurrentReplicasWithDifferentCandidates_WhenTheyAskAtOnce_ThenEveryOneGetsTheSameOfferedKey()
    {
        // Arrange: storage of its own, empty, so the first insert and the losers' read-back both run; one store
        // instance per caller, as on separate replicas.
        await using IsolatedHashKeys isolated = await CreateIsolatedAsync();
        byte[][] candidates = [.. Enumerable.Range(0, 16).Select(_ => Candidate())];
        IHashKeyStore[] replicas = [.. candidates.Select(_ => isolated.Open())];
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Act
        Task<byte[]>[] asks = [.. candidates.Select((c, i) => Task.Run(async () =>
        {
            await start.Task;
            return await replicas[i].GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, c, Ct);
        }, Ct))];
        start.SetResult();
        byte[][] keys = await Task.WhenAll(asks);
        byte[] later = await isolated.Open().GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, Candidate(), Ct);

        // Assert
        byte[] winner = keys[0];
        candidates.ShouldContain(c => c.SequenceEqual(winner), "the stored key is one that a caller offered");
        keys.ShouldAllBe(k => k.SequenceEqual(winner));
        later.ShouldBe(winner, "a new store instance reads the same stored key");
    }

    [Fact]
    public async Task GivenAnEmptyStore_WhenACandidateIsOffered_ThenThatCandidateIsStoredAndReturned()
    {
        // Arrange
        await using IsolatedHashKeys isolated = await CreateIsolatedAsync();
        byte[] offered = Candidate();

        // Act
        byte[] key = await isolated.Open().GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, offered, Ct);
        byte[] again = await isolated.Open().GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, Candidate(), Ct);

        // Assert
        key.ShouldBe(offered);
        again.ShouldBe(offered);
    }

    [Fact]
    public async Task GivenAReturnedKey_WhenTheCallerChangesIt_ThenTheStoredKeyIsUnchanged()
    {
        // Arrange
        byte[] key = await Store.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, Candidate(), Ct);
        byte[] original = [.. key];

        // Act
        Array.Clear(key);
        byte[] again = await Store.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, Candidate(), Ct);

        // Assert
        again.ShouldBe(original);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(IHashKeyStore.KeyLength - 1)]
    [InlineData(IHashKeyStore.KeyLength + 1)]
    public async Task GivenACandidateOfTheWrongLength_WhenOffered_ThenItIsRefused(int length)
    {
        // Act
        ArgumentException refused = await Should.ThrowAsync<ArgumentException>(() => Store.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, new byte[length], Ct));

        // Assert
        refused.ParamName.ShouldBe("candidate");
    }
}

/// <summary>Isolated, initially empty hash-key storage: <see cref="Open"/> gives a new store instance over it each call.</summary>
public sealed class IsolatedHashKeys(Func<IHashKeyStore> open, Func<ValueTask>? remove = null) : IAsyncDisposable
{
    public IHashKeyStore Open() => open();

    public ValueTask DisposeAsync() => remove?.Invoke() ?? ValueTask.CompletedTask;
}
