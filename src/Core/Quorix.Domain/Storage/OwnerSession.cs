// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// A signed-in owner's session as stored: the SHA-256 of the session token, never the token itself (INV-20).
/// </summary>
/// <param name="OwnerId">The owner it authenticates.</param>
/// <param name="TokenHash">SHA-256 of the token's text.</param>
/// <param name="CredentialHash">The passkey that started it, so removing that passkey ends the session.</param>
/// <param name="IssuedAt">When the owner signed in.</param>
/// <param name="ExpiresAt">When it stops working.</param>
/// <param name="PasskeyRegistration">
/// The <see cref="OwnerPasskey.Registration"/> of the passkey as it was verified at sign-in. The session works only
/// while the stored passkey still carries it.
/// </param>
/// <param name="Generation">
/// The owner's session generation (<see cref="IOwnerCredentialStore.GetSessionGenerationAsync"/>) as it was read
/// before the sign-in's passkey was checked. Signing out everywhere replaces the owner's value, so the session
/// works only while the two are equal.
/// </param>
public sealed record OwnerSession(QxId OwnerId, ContentHash TokenHash, ContentHash CredentialHash, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, Guid PasskeyRegistration, Guid Generation);
