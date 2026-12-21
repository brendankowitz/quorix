// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The <see cref="IHashKeyStore"/> contract: one key per purpose, stored first-come and never replaced. A purpose's key
/// may already be stored by an earlier test sharing the storage, so each test checks only what holds either way.
/// </summary>
public abstract class HashKeyStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private IHashKeyStore Store => Storage.HashKeys;

    private static byte[] Candidate() => RandomNumberGenerator.GetBytes(IHashKeyStore.KeyLength);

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
    public async Task GivenConcurrentCallersWithDifferentCandidates_WhenTheyAskAtOnce_ThenEveryOneGetsTheSameKey()
    {
        // Arrange
        byte[][] candidates = [.. Enumerable.Range(0, 16).Select(_ => Candidate())];

        // Act
        byte[][] keys = await Task.WhenAll(candidates.Select(c => Task.Run(() => Store.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, c, Ct), Ct)));
        byte[] after = await Store.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, Candidate(), Ct);

        // Assert
        keys.ShouldAllBe(k => k.SequenceEqual(after));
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
