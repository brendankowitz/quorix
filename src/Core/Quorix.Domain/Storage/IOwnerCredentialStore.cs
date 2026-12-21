// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// What an owner signs in with: passkeys, sessions and the optional contact email. Kept apart from
/// <see cref="IOwnerStore"/>, whose rows are public facts. Storage contract: one partition per owner holding an
/// <c>account</c> row (the passkey count), one row per passkey, one per session and at most one email row; plus
/// one insert-only index row per credential ID hash, in partitions of their own, naming its owner. A passkey
/// row and the count always change together in one entity-group transaction under If-Match, so the count is
/// exact and concurrent callers never pass a limit. The store holds no business rules and never sees a
/// credential or an email in the clear: the host seals both.
/// </summary>
public interface IOwnerCredentialStore
{
    /// <summary>
    /// Stores an owner's first passkey, creating the owner's account row with it. Exactly one of any number of
    /// concurrent callers for one owner gets <see cref="PasskeyAddition.Added"/>; the rest, and any later call,
    /// get <see cref="PasskeyAddition.AlreadyHasPasskey"/>. <see cref="PasskeyAddition.CredentialTaken"/> when
    /// the credential ID is stored for another owner. A credential ID belongs to the first owner that stored it,
    /// for good: removing the passkey lets that owner store it again, and nobody else.
    /// </summary>
    Task<PasskeyAddition> TryAddFirstPasskeyAsync(OwnerPasskey passkey, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a further passkey for an owner that has one, unless the owner already holds
    /// <paramref name="maxPasskeys"/>. The count and the insert are one atomic step.
    /// </summary>
    Task<PasskeyAddition> TryAddPasskeyAsync(OwnerPasskey passkey, int maxPasskeys, CancellationToken cancellationToken);

    /// <summary>How many passkeys the owner holds; zero for an owner that never signed in (one point read).</summary>
    Task<int> CountPasskeysAsync(QxId ownerId, CancellationToken cancellationToken);

    /// <summary>The owner's passkey with this credential ID hash and its concurrency token, or null.</summary>
    Task<Versioned<OwnerPasskey>?> GetPasskeyAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken);

    /// <summary>The owner a credential ID hash is registered to, or null.</summary>
    Task<QxId?> FindPasskeyOwnerAsync(ContentHash credentialHash, CancellationToken cancellationToken);

    /// <summary>The owner's passkeys, oldest first.</summary>
    Task<IReadOnlyList<OwnerPasskey>> ListPasskeysAsync(QxId ownerId, CancellationToken cancellationToken);

    /// <summary>Replaces a passkey (its counter and last use) only if the stored token equals <paramref name="expected"/>.</summary>
    Task<ConditionalWriteResult> UpdatePasskeyAsync(OwnerPasskey passkey, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a passkey and frees its place in the count, as one atomic step, unless it is the owner's last.
    /// Its index row goes too, so the authenticator could be registered again.
    /// </summary>
    Task<PasskeyRemoval> RemovePasskeyAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken);

    /// <summary>Stores a session. A token hash is 256 random bits, so a hash already stored is a fault: <see cref="InvalidOperationException"/>.</summary>
    Task AddSessionAsync(OwnerSession session, CancellationToken cancellationToken);

    /// <summary>The owner's session with this token hash, or null. Expired sessions may still be returned; callers check expiry.</summary>
    Task<OwnerSession?> GetSessionAsync(QxId ownerId, ContentHash tokenHash, CancellationToken cancellationToken);

    /// <summary>Every stored session of the owner, expired ones included.</summary>
    Task<IReadOnlyList<OwnerSession>> ListSessionsAsync(QxId ownerId, CancellationToken cancellationToken);

    /// <summary>Deletes a session. Idempotent: no row, no change.</summary>
    Task RemoveSessionAsync(QxId ownerId, ContentHash tokenHash, CancellationToken cancellationToken);

    /// <summary>Stores the owner's sealed contact email, replacing any earlier one; null deletes it.</summary>
    Task SetEmailAsync(QxId ownerId, string? sealedEmail, CancellationToken cancellationToken);

    /// <summary>The owner's sealed contact email, or null.</summary>
    Task<string?> GetEmailAsync(QxId ownerId, CancellationToken cancellationToken);

    /// <summary>
    /// The owner's session generation: the value every session of the owner must carry to be accepted.
    /// <see cref="Guid.Empty"/> until it is first advanced (one point read).
    /// </summary>
    Task<Guid> GetSessionGenerationAsync(QxId ownerId, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the owner's session generation with <paramref name="value"/> in one write, so every session that
    /// carries an earlier value stops being accepted, those not stored yet included.
    /// </summary>
    Task AdvanceSessionGenerationAsync(QxId ownerId, Guid value, CancellationToken cancellationToken);

    /// <summary>Records that <paramref name="change"/> is under way for the owner at <paramref name="at"/>, replacing an earlier mark of the same kind.</summary>
    Task MarkChangeAsync(QxId ownerId, OwnerChange change, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>When <paramref name="change"/> was last marked for the owner, or null if never. The caller decides how long a mark counts.</summary>
    Task<DateTimeOffset?> GetChangeAsync(QxId ownerId, OwnerChange change, CancellationToken cancellationToken);
}
