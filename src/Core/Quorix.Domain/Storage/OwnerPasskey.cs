// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// One of an owner's passkeys as stored. The credential itself (its ID, public key and flags) is sealed by the host
/// before it reaches storage, so a store sees only <paramref name="SealedCredential"/>; rows are found by the
/// SHA-256 of the credential ID. Never returned by any API.
/// </summary>
/// <param name="OwnerId">The owner it signs in.</param>
/// <param name="CredentialHash">SHA-256 of the WebAuthn credential ID.</param>
/// <param name="SealedCredential">The encrypted credential record; opaque to storage.</param>
/// <param name="SignCount">The authenticator's signature counter at its last use; zero for authenticators that keep none.</param>
/// <param name="CreatedAt">When it was registered.</param>
/// <param name="LastUsedAt">When it last signed in (its registration, until then).</param>
/// <param name="Registration">
/// A random value chosen when the passkey was registered and kept for as long as that registration is stored. The
/// same credential removed and registered again gets a new one, so a session names the registration that proved it.
/// </param>
public sealed record OwnerPasskey(QxId OwnerId, ContentHash CredentialHash, string SealedCredential, uint SignCount, DateTimeOffset CreatedAt, DateTimeOffset LastUsedAt, Guid Registration);
