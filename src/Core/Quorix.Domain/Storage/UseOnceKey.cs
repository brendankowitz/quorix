// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The key of a single-use marker: what it guards, the agent it belongs to (absent only for the anonymous
/// kinds, registration challenges and passkey ceremonies) and a hash of the used value.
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

        bool anonymous = kind is UseOnceKind.RegistrationChallenge or UseOnceKind.PasskeyCeremony;
        if (anonymous != (agent is null))
        {
            throw new ArgumentException(anonymous
                ? "A registration challenge or passkey ceremony marker belongs to no agent."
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
