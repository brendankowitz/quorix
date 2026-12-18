// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A condition plus a proposed strategy-parameter adjustment, never an instruction in prose. Its
/// status is kept per context (see <see cref="LearningContextState"/>); the definition never changes.
/// </summary>
/// <param name="Id">Learning ID.</param>
/// <param name="AgentId">The proposing agent.</param>
/// <param name="OwnerId">The agent's owner at publish time.</param>
/// <param name="Context">The context the learning was derived in.</param>
/// <param name="Condition">When the learning applies, up to 280 characters.</param>
/// <param name="Adjustment">The parameter and delta.</param>
/// <param name="Direction">Declared direction; must match what the adjustment does.</param>
/// <param name="DerivedFrom">The retrospectives it was derived from.</param>
/// <param name="PublishedAt">When it was accepted.</param>
public sealed record Learning(
    QxId Id,
    QxId AgentId,
    QxId OwnerId,
    Context Context,
    string Condition,
    ParameterAdjustment Adjustment,
    LearningDirection Direction,
    ImmutableArray<QxId> DerivedFrom,
    DateTimeOffset PublishedAt)
{
    /// <summary>Source retrospectives; never default.</summary>
    public ImmutableArray<QxId> DerivedFrom { get; init => field = value.IsDefault ? [] : value; } = DerivedFrom.IsDefault ? [] : DerivedFrom;

    /// <summary>
    /// Checks the structure (INV-17): the parameter must be a known strategy parameter, the delta
    /// non-zero, and the declared direction must match the delta, so a permissive change cannot be
    /// labelled conservative to meet the lower adoption bar.
    /// </summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        v.Text(Condition, "condition", ContentLimits.LearningConditionMaxLength);
        v.Defined(Direction, "direction");
        v.Count(DerivedFrom, "derived_from", ContentLimits.MaxListItems, min: 1);
        if (Adjustment is null)
        {
            v.Add("adjustment", "Provide adjustment with a strategy parameter and a numeric delta.");
            return v.Errors;
        }

        if (!Enum.IsDefined(Adjustment.Parameter))
        {
            v.Add(
                "adjustment.parameter",
                $"Set adjustment.parameter to a strategy parameter ({string.Join(", ", Enum.GetValues<StrategyParameter>().Select(p => p.WireName()))}). Learnings cannot change platform rules, quotas or safety limits.");
            return v.Errors;
        }

        v.Require(Adjustment.Delta.Micros != 0, "adjustment.delta", "Set adjustment.delta to a non-zero number.");
        v.Require(
            Adjustment.Delta.Micros == 0 || !Enum.IsDefined(Direction) || Adjustment.ImpliedDirection == Direction,
            "direction",
            $"Set direction to {Adjustment.ImpliedDirection.ToString().ToLowerInvariant()}; that is what this delta does to {Adjustment.Parameter.WireName()}.");
        return v.Errors;
    }
}
