// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>
/// An in-memory credential store that lets a test run something at the two points where a sign-in can be
/// overtaken by another request: just before the passkey's use is recorded, and just before the session is stored.
/// </summary>
public sealed class InterleavedOwnerCredentialStore : IOwnerCredentialStore
{
    private readonly InMemoryOwnerCredentialStore _inner = new(new InMemoryDatabase());

    /// <summary>Runs once, before the next passkey update reaches storage, then clears.</summary>
    public Func<IOwnerCredentialStore, OwnerPasskey, Task>? BeforeNextPasskeyUpdate { get; set; }

    /// <summary>Runs once, before the next session is stored, then clears.</summary>
    public Func<IOwnerCredentialStore, OwnerSession, Task>? BeforeNextSession { get; set; }

    public Task<PasskeyAddition> TryAddFirstPasskeyAsync(OwnerPasskey passkey, CancellationToken cancellationToken) => _inner.TryAddFirstPasskeyAsync(passkey, cancellationToken);

    public Task<PasskeyAddition> TryAddPasskeyAsync(OwnerPasskey passkey, int maxPasskeys, CancellationToken cancellationToken) => _inner.TryAddPasskeyAsync(passkey, maxPasskeys, cancellationToken);

    public Task<int> CountPasskeysAsync(QxId ownerId, CancellationToken cancellationToken) => _inner.CountPasskeysAsync(ownerId, cancellationToken);

    public Task<Versioned<OwnerPasskey>?> GetPasskeyAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken) => _inner.GetPasskeyAsync(ownerId, credentialHash, cancellationToken);

    public Task<QxId?> FindPasskeyOwnerAsync(ContentHash credentialHash, CancellationToken cancellationToken) => _inner.FindPasskeyOwnerAsync(credentialHash, cancellationToken);

    public Task<IReadOnlyList<OwnerPasskey>> ListPasskeysAsync(QxId ownerId, CancellationToken cancellationToken) => _inner.ListPasskeysAsync(ownerId, cancellationToken);

    public async Task<ConditionalWriteResult> UpdatePasskeyAsync(OwnerPasskey passkey, VersionToken expected, CancellationToken cancellationToken)
    {
        if (BeforeNextPasskeyUpdate is { } before)
        {
            BeforeNextPasskeyUpdate = null;
            await before(_inner, passkey);
        }

        return await _inner.UpdatePasskeyAsync(passkey, expected, cancellationToken);
    }

    public Task<PasskeyRemoval> RemovePasskeyAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken) => _inner.RemovePasskeyAsync(ownerId, credentialHash, cancellationToken);

    public async Task AddSessionAsync(OwnerSession session, CancellationToken cancellationToken)
    {
        if (BeforeNextSession is { } before)
        {
            BeforeNextSession = null;
            await before(_inner, session);
        }

        await _inner.AddSessionAsync(session, cancellationToken);
    }

    public Task<OwnerSession?> GetSessionAsync(QxId ownerId, ContentHash tokenHash, CancellationToken cancellationToken) => _inner.GetSessionAsync(ownerId, tokenHash, cancellationToken);

    public Task<IReadOnlyList<OwnerSession>> ListSessionsAsync(QxId ownerId, CancellationToken cancellationToken) => _inner.ListSessionsAsync(ownerId, cancellationToken);

    public Task RemoveSessionAsync(QxId ownerId, ContentHash tokenHash, CancellationToken cancellationToken) => _inner.RemoveSessionAsync(ownerId, tokenHash, cancellationToken);

    public Task SetEmailAsync(QxId ownerId, string? sealedEmail, CancellationToken cancellationToken) => _inner.SetEmailAsync(ownerId, sealedEmail, cancellationToken);

    public Task<string?> GetEmailAsync(QxId ownerId, CancellationToken cancellationToken) => _inner.GetEmailAsync(ownerId, cancellationToken);

    public Task<Guid> GetSessionGenerationAsync(QxId ownerId, CancellationToken cancellationToken) => _inner.GetSessionGenerationAsync(ownerId, cancellationToken);

    public Task AdvanceSessionGenerationAsync(QxId ownerId, Guid value, CancellationToken cancellationToken) => _inner.AdvanceSessionGenerationAsync(ownerId, value, cancellationToken);

    public Task MarkChangeAsync(QxId ownerId, OwnerChange change, DateTimeOffset at, CancellationToken cancellationToken) => _inner.MarkChangeAsync(ownerId, change, at, cancellationToken);

    public Task<DateTimeOffset?> GetChangeAsync(QxId ownerId, OwnerChange change, CancellationToken cancellationToken) => _inner.GetChangeAsync(ownerId, change, cancellationToken);
}
