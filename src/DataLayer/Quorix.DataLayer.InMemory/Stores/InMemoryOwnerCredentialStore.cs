// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IOwnerCredentialStore"/>. An owner's passkey count is the number of its passkey entries.</summary>
public sealed class InMemoryOwnerCredentialStore(InMemoryDatabase database) : IOwnerCredentialStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<PasskeyAddition> TryAddFirstPasskeyAsync(OwnerPasskey passkey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        lock (_db.Gate)
        {
            if (Count(passkey.OwnerId) > 0)
            {
                return Task.FromResult(PasskeyAddition.AlreadyHasPasskey);
            }

            return Task.FromResult(Add(passkey));
        }
    }

    public Task<PasskeyAddition> TryAddPasskeyAsync(OwnerPasskey passkey, int maxPasskeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        ArgumentOutOfRangeException.ThrowIfNegative(maxPasskeys);
        lock (_db.Gate)
        {
            int held = Count(passkey.OwnerId);
            if (held == 0)
            {
                return Task.FromResult(PasskeyAddition.NoPasskeyYet);
            }

            // A taken credential is reported before the limit, as the Azure adapter does: its index insert comes first.
            return Task.FromResult(_db.OwnerPasskeys.ContainsKey(passkey.CredentialHash) || IndexedForAnother(passkey)
                ? PasskeyAddition.CredentialTaken
                : held >= maxPasskeys ? PasskeyAddition.LimitReached : Add(passkey));
        }
    }

    public Task<int> CountPasskeysAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Count(ownerId));
        }
    }

    public Task<Versioned<OwnerPasskey>?> GetPasskeyAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OwnerPasskeys.TryGetValue(credentialHash, out (OwnerPasskey Passkey, VersionToken Token) stored) && stored.Passkey.OwnerId == ownerId
                ? new Versioned<OwnerPasskey>(stored.Passkey, stored.Token)
                : null);
        }
    }

    public Task<QxId?> FindPasskeyOwnerAsync(ContentHash credentialHash, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OwnerPasskeys.TryGetValue(credentialHash, out (OwnerPasskey Passkey, VersionToken Token) stored) ? stored.Passkey.OwnerId : (QxId?)null);
        }
    }

    public Task<IReadOnlyList<OwnerPasskey>> ListPasskeysAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<OwnerPasskey>>([.. _db.OwnerPasskeys.Values
                .Select(p => p.Passkey)
                .Where(p => p.OwnerId == ownerId)
                .OrderBy(p => p.CreatedAt)
                .ThenBy(p => p.CredentialHash.Value, StringComparer.Ordinal)]);
        }
    }

    public Task<ConditionalWriteResult> UpdatePasskeyAsync(OwnerPasskey passkey, VersionToken expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        lock (_db.Gate)
        {
            if (!_db.OwnerPasskeys.TryGetValue(passkey.CredentialHash, out (OwnerPasskey Passkey, VersionToken Token) stored) || stored.Passkey.OwnerId != passkey.OwnerId)
            {
                return Task.FromResult(ConditionalWriteResult.NotFound);
            }

            if (stored.Token != expected)
            {
                return Task.FromResult(ConditionalWriteResult.PreconditionFailed);
            }

            VersionToken token = _db.NextToken();
            _db.OwnerPasskeys[passkey.CredentialHash] = (passkey, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task<PasskeyRemoval> RemovePasskeyAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (!_db.OwnerPasskeys.TryGetValue(credentialHash, out (OwnerPasskey Passkey, VersionToken Token) stored) || stored.Passkey.OwnerId != ownerId)
            {
                return Task.FromResult(PasskeyRemoval.NotFound);
            }

            if (Count(ownerId) == 1)
            {
                return Task.FromResult(PasskeyRemoval.LastPasskey);
            }

            _db.OwnerPasskeys.Remove(credentialHash);
            return Task.FromResult(PasskeyRemoval.Removed);
        }
    }

    public Task AddSessionAsync(OwnerSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_db.Gate)
        {
            if (!_db.OwnerSessions.TryAdd((session.OwnerId, session.TokenHash), session))
            {
                throw new InvalidOperationException("A fresh owner session collided with a stored one; the random source is broken.");
            }

            return Task.CompletedTask;
        }
    }

    public Task<OwnerSession?> GetSessionAsync(QxId ownerId, ContentHash tokenHash, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OwnerSessions.GetValueOrDefault((ownerId, tokenHash)));
        }
    }

    public Task<IReadOnlyList<OwnerSession>> ListSessionsAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<OwnerSession>>([.. _db.OwnerSessions.Values.Where(s => s.OwnerId == ownerId)]);
        }
    }

    public Task RemoveSessionAsync(QxId ownerId, ContentHash tokenHash, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.OwnerSessions.Remove((ownerId, tokenHash));
            return Task.CompletedTask;
        }
    }

    public Task SetEmailAsync(QxId ownerId, string? sealedEmail, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (sealedEmail is null)
            {
                _db.OwnerEmails.Remove(ownerId);
            }
            else
            {
                _db.OwnerEmails[ownerId] = sealedEmail;
            }

            return Task.CompletedTask;
        }
    }

    public Task<string?> GetEmailAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OwnerEmails.GetValueOrDefault(ownerId));
        }
    }

    private int Count(QxId ownerId) => _db.OwnerPasskeys.Values.Count(p => p.Passkey.OwnerId == ownerId);

    private bool IndexedForAnother(OwnerPasskey passkey) =>
        _db.OwnerCredentialIndex.TryGetValue(passkey.CredentialHash, out QxId first) && first != passkey.OwnerId;

    private PasskeyAddition Add(OwnerPasskey passkey)
    {
        if (IndexedForAnother(passkey) || !_db.OwnerPasskeys.TryAdd(passkey.CredentialHash, (passkey, _db.NextToken())))
        {
            return PasskeyAddition.CredentialTaken;
        }

        _db.OwnerCredentialIndex[passkey.CredentialHash] = passkey.OwnerId;
        return PasskeyAddition.Added;
    }

    public Task<Guid> GetSessionGenerationAsync(QxId ownerId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OwnerSessionGenerations.GetValueOrDefault(ownerId));
        }
    }

    public Task AdvanceSessionGenerationAsync(QxId ownerId, Guid value, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.OwnerSessionGenerations[ownerId] = value;
            return Task.CompletedTask;
        }
    }

    public Task MarkChangeAsync(QxId ownerId, OwnerChange change, DateTimeOffset at, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            _db.OwnerChanges[(ownerId, change)] = at;
            return Task.CompletedTask;
        }
    }

    public Task<DateTimeOffset?> GetChangeAsync(QxId ownerId, OwnerChange change, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.OwnerChanges.TryGetValue((ownerId, change), out DateTimeOffset at) ? at : (DateTimeOffset?)null);
        }
    }
}
