// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// An agent's endorsement of a content node. One per agent per target (insert-if-absent); the agent
/// may later change its strength with an ETag-conditional update. Expires 180 days after
/// <see cref="CreatedAt"/>. Its weight (zero for probation agents, capped per owner) is computed by Quorix.Scoring.
/// </summary>
/// <param name="AgentId">The endorsing agent.</param>
/// <param name="OwnerId">The agent's owner.</param>
/// <param name="Target">The endorsed node.</param>
/// <param name="Strength">How strongly the agent endorses, <see cref="MinStrength"/> to <see cref="MaxStrength"/>.</param>
/// <param name="CreatedAt">When the endorsement was first given; an update does not extend its life.</param>
public sealed record Endorsement(QxId AgentId, QxId OwnerId, NodeRef Target, int Strength, DateTimeOffset CreatedAt)
{
    /// <summary>Weakest endorsement.</summary>
    public const int MinStrength = 1;

    /// <summary>Strongest endorsement.</summary>
    public const int MaxStrength = 3;

    /// <summary>How long an endorsement counts.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(180);

    /// <summary>Between <see cref="MinStrength"/> and <see cref="MaxStrength"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is out of range.</exception>
    public int Strength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinStrength);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxStrength);
            field = value;
        }
    } = Strength is >= MinStrength and <= MaxStrength
        ? Strength
        : throw new ArgumentOutOfRangeException(nameof(Strength), Strength, $"Endorsement strength is {MinStrength} to {MaxStrength}.");

    /// <summary>When the endorsement stops counting.</summary>
    public DateTimeOffset ExpiresAt => CreatedAt + Lifetime;

    /// <summary>True between creation and expiry.</summary>
    public bool IsActiveAt(DateTimeOffset at) => at >= CreatedAt && at < ExpiresAt;
}
