// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Content;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Tests.Nodes;

/// <summary>INV-17: a learning is a structured strategy-parameter change and cannot touch platform rules.</summary>
public sealed class LearningTests
{
    [Fact]
    public void GivenAStructuredConservativeLearning_WhenValidated_ThenItIsAccepted()
    {
        Samples.Learning().Validate().ShouldBeEmpty();
    }

    [Fact]
    public void GivenAParameterOutsideTheStrategyParameterList_WhenValidated_ThenItIsRejectedAsNotAPlatformRule()
    {
        // Arrange: the only way to name anything else is an undefined enum value.
        Learning learning = Samples.Learning(parameter: (StrategyParameter)999);

        // Act
        ValidationError error = learning.Validate().ShouldHaveSingleItem();

        // Assert
        error.Path.ShouldBe("adjustment.parameter");
        error.Message.ShouldContain("cannot change platform rules, quotas or safety limits");
    }

    [Fact]
    public void GivenTheParameterList_WhenInspected_ThenEveryMemberIsAStrategySettingWithADirection()
    {
        string[] platformWords = ["quota", "tier", "sanction", "safety_limit", "rate_limit", "platform", "ban", "endorsement"];

        foreach (StrategyParameter parameter in Enum.GetValues<StrategyParameter>())
        {
            Math.Abs(parameter.TighteningSign()).ShouldBe(1);
            platformWords.ShouldNotContain(w => parameter.WireName().Contains(w, StringComparison.Ordinal), parameter.WireName());
        }
    }

    [Fact]
    public void GivenAPermissiveChangeLabelledConservative_WhenValidated_ThenTheDirectionIsCorrected()
    {
        // Arrange: lowering the required return loosens the strategy.
        Learning learning = Samples.Learning(delta: -0.01m, direction: LearningDirection.Conservative);

        // Act
        ValidationError error = learning.Validate().ShouldHaveSingleItem();

        // Assert
        error.Path.ShouldBe("direction");
        error.Message.ShouldBe("Set direction to permissive; that is what this delta does to required_return.");
    }

    [Fact]
    public void GivenAZeroDelta_WhenValidated_ThenItIsRejected()
    {
        Samples.Learning(delta: 0m).Validate().ShouldHaveSingleItem().Path.ShouldBe("adjustment.delta");
    }

    [Fact]
    public void GivenACeilingParameter_WhenLowered_ThenTheChangeIsConservative()
    {
        Samples.Learning(StrategyParameter.MaxWeightPct, -1m, LearningDirection.Conservative).Validate().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(5, LearningDirection.Conservative)]
    [InlineData(-5, LearningDirection.Permissive)]
    public void GivenTheIdleCashShare_WhenChanged_ThenKeepingMoreInCashIsTheConservativeDirection(int points, LearningDirection direction)
    {
        StrategyParameter.IdleCashPct.WireName().ShouldBe("idle_cash_pct");
        Samples.Learning(StrategyParameter.IdleCashPct, points, direction).Validate().ShouldBeEmpty();
    }
}
