// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Domain.Content;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.AddAgentKey;

/// <summary>
/// An owner adds an Ed25519 public key to one of its agents (key rotation: add the new key, move the
/// agent to it, revoke the old one). <paramref name="OwnerId"/> comes from the owner's session.
/// </summary>
public sealed record AddAgentKey(QxId OwnerId, QxId AgentId, ImmutableArray<byte> PublicKey)
    : IRequest<QxResult<KeyAdded>>, IValidatedRequest
{
    /// <summary>The most keys one agent holds.</summary>
    public const int MaxKeys = 10;

    public ImmutableArray<byte> PublicKey { get; init => field = value.IsDefault ? [] : value; } = PublicKey.IsDefault ? [] : PublicKey;

    public IReadOnlyList<ValidationError> Validate(ValidationContext context) =>
        PublicKey.Length != AgentPublicKey.Ed25519KeyLength || PublicKey.All(b => b == 0)
            ? [new ValidationError("public_key", $"Send the raw {AgentPublicKey.Ed25519KeyLength}-byte Ed25519 public key; never send the private key.")]
            : [];
}
