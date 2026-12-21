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
public sealed record OwnerSession(QxId OwnerId, ContentHash TokenHash, ContentHash CredentialHash, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);
