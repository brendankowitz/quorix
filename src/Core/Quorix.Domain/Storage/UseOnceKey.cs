// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The key of a single-use marker: what it guards, the agent it belongs to (absent only for anonymous
/// registration challenges) and a hash of the used value.
/// </summary>
public sealed record UseOnceKey
{
    /// <exception cref="ArgumentException">An agent-scoped kind has no agent, or an anonymous kind has one.</exception>
    public UseOnceKey(UseOnceKind kind, QxId? agent, ContentHash value)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if ((kind == UseOnceKind.RegistrationChallenge) != (agent is null))
        {
            throw new ArgumentException(kind == UseOnceKind.RegistrationChallenge
                ? "A registration challenge marker belongs to no agent."
                : "This marker belongs to an agent; pass its ID.", nameof(agent));
        }

        if (value.Value is null)
        {
            throw new ArgumentException("Give the hash of the used value.", nameof(value));
        }

        Kind = kind;
        Agent = agent;
        Value = value;
    }

    public UseOnceKind Kind { get; }

    public QxId? Agent { get; }

    public ContentHash Value { get; }
}
