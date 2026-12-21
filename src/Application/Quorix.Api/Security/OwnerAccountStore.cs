// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>The user type the framework's passkey handler works with: an owner, by ID.</summary>
public sealed record OwnerAccount(QxId Id);

/// <summary>
/// Gives ASP.NET Core's passkey handler the lookups it needs over <see cref="IOwnerCredentialStore"/>, and
/// converts between its <see cref="UserPasskeyInfo"/> and the sealed <see cref="OwnerPasskey"/> rows. Nothing
/// else of ASP.NET Core Identity is used: accounts are created, changed and removed through our own stores, so
/// the write methods here are not supported. One instance per request; it remembers the passkey row an
/// assertion was checked against (<see cref="Presented"/>) so the caller can update exactly that version.
/// </summary>
public sealed class OwnerAccountStore(IOwnerCredentialStore credentials, OwnerDataProtector protector) : IUserPasskeyStore<OwnerAccount>
{
    private const string Purpose = "passkey";

    /// <summary>The stored passkey the handler last looked up for an assertion, with its concurrency token.</summary>
    public Versioned<OwnerPasskey>? Presented { get; private set; }

    /// <summary>The owner's session generation, read just before <see cref="Presented"/> was.</summary>
    public Guid PresentedGeneration { get; private set; }

    /// <summary>The storage key of a credential ID.</summary>
    public static ContentHash CredentialHash(ReadOnlySpan<byte> credentialId) => ContentHash.Of(credentialId);

    /// <summary>The row to store for a verified passkey: a new one with a fresh <paramref name="registration"/>, or a used one keeping its own.</summary>
    public OwnerPasskey Seal(QxId ownerId, UserPasskeyInfo passkey, DateTimeOffset createdAt, DateTimeOffset lastUsedAt, Guid registration)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        ContentHash hash = CredentialHash(passkey.CredentialId);
        StoredCredential stored = new(passkey.CredentialId, passkey.PublicKey, passkey.Transports, passkey.IsUserVerified, passkey.IsBackupEligible, passkey.IsBackedUp);
        return new OwnerPasskey(ownerId, hash, protector.Seal(Purpose, Binding(ownerId, hash), JsonSerializer.SerializeToUtf8Bytes(stored)), passkey.SignCount, createdAt, lastUsedAt, registration);
    }

    public Task<OwnerAccount?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        // No read: an ID is an account only through its passkeys, which every caller looks up next.
        Task.FromResult(QxId.TryParse(userId, out QxId id) ? new OwnerAccount(id) : null);

    public Task<string> GetUserIdAsync(OwnerAccount user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Task.FromResult(user.Id.ToString());
    }

    public async Task<OwnerAccount?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken) =>
        await credentials.FindPasskeyOwnerAsync(CredentialHash(credentialId), cancellationToken) is { } owner ? new OwnerAccount(owner) : null;

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(OwnerAccount user, byte[] credentialId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);

        // Read before the passkey, and so before anything about this sign-in is checked: a sign-out everywhere
        // that lands at any later point replaces the value, and the session this sign-in stores is not accepted.
        PresentedGeneration = await credentials.GetSessionGenerationAsync(user.Id, cancellationToken);
        Presented = await credentials.GetPasskeyAsync(user.Id, CredentialHash(credentialId), cancellationToken);
        return Presented is null ? null : Open(Presented.Value);
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(OwnerAccount user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return [.. (await credentials.ListPasskeysAsync(user.Id, cancellationToken)).Select(Open)];
    }

    public Task AddOrUpdatePasskeyAsync(OwnerAccount user, UserPasskeyInfo passkey, CancellationToken cancellationToken) => throw Unsupported();

    public Task RemovePasskeyAsync(OwnerAccount user, byte[] credentialId, CancellationToken cancellationToken) => throw Unsupported();

    public Task<IdentityResult> CreateAsync(OwnerAccount user, CancellationToken cancellationToken) => throw Unsupported();

    public Task<IdentityResult> UpdateAsync(OwnerAccount user, CancellationToken cancellationToken) => throw Unsupported();

    public Task<IdentityResult> DeleteAsync(OwnerAccount user, CancellationToken cancellationToken) => throw Unsupported();

    public Task<OwnerAccount?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => throw Unsupported();

    public Task<string?> GetUserNameAsync(OwnerAccount user, CancellationToken cancellationToken) => throw Unsupported();

    public Task<string?> GetNormalizedUserNameAsync(OwnerAccount user, CancellationToken cancellationToken) => throw Unsupported();

    public Task SetUserNameAsync(OwnerAccount user, string? userName, CancellationToken cancellationToken) => throw Unsupported();

    public Task SetNormalizedUserNameAsync(OwnerAccount user, string? normalizedName, CancellationToken cancellationToken) => throw Unsupported();

    public void Dispose()
    {
    }

    private static string Binding(QxId ownerId, ContentHash hash) => $"{ownerId}/{hash.Value}";

    private static NotSupportedException Unsupported() => new("Owner accounts are written through IOwnerStore and IOwnerCredentialStore, not ASP.NET Core Identity.");

    private UserPasskeyInfo Open(OwnerPasskey passkey)
    {
        if (!protector.TryOpen(Purpose, Binding(passkey.OwnerId, passkey.CredentialHash), passkey.SealedCredential, out byte[]? opened)
            || JsonSerializer.Deserialize<StoredCredential>(opened) is not { } stored)
        {
            throw new InvalidDataException($"A passkey of owner {passkey.OwnerId} cannot be opened with the configured Owners:DataKey or its retired keys.");
        }

        // Attestation is not requested or kept (ADR: attestation none), so the two attestation blobs are empty.
        return new UserPasskeyInfo(stored.Id, stored.PublicKey, passkey.CreatedAt, passkey.SignCount, stored.Transports, stored.UserVerified, stored.BackupEligible, stored.BackedUp, [], []);
    }

    /// <summary>The part of a passkey that is sealed: everything that identifies the authenticator or its key.</summary>
    private sealed record StoredCredential(byte[] Id, byte[] PublicKey, string[]? Transports, bool UserVerified, bool BackupEligible, bool BackedUp);
}
