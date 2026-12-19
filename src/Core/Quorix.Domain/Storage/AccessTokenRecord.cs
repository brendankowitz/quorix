// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// An issued access token as stored: the SHA-256 of the token, never the token itself (INV-20). The
/// token is bound to the key whose signed assertion obtained it, so revoking that key ends the token.
/// </summary>
/// <param name="AgentId">The agent it authenticates.</param>
/// <param name="TokenHash">SHA-256 of the token's text.</param>
/// <param name="KeyThumbprint">Thumbprint of the agent key the token was issued for.</param>
/// <param name="KeyIncarnation">That key's <see cref="AgentPublicKey.Incarnation"/>: the token works only while this incarnation of the key is on the agent.</param>
/// <param name="Scopes">What it allows.</param>
/// <param name="IssuedAt">When it was issued.</param>
/// <param name="ExpiresAt">When it stops working.</param>
/// <param name="Audience">
/// The resource (RFC 8707) the token was issued for, as the server's canonical identifier; the token works
/// only there. Null on tokens stored before audiences were recorded: every one of those was issued for the
/// same origin, and they expire within the token lifetime.
/// </param>
public sealed record AccessTokenRecord(QxId AgentId, ContentHash TokenHash, string KeyThumbprint, Guid KeyIncarnation, AccessScopes Scopes, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, string? Audience);
