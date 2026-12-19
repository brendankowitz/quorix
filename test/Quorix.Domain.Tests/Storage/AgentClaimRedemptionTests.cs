// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Domain.Tests.Storage;

public sealed class AgentClaimRedemptionTests
{
    private static readonly QxId Owner = QxId.Create(1_700_000_000_000, 1, 1);
    private static readonly DateTimeOffset At = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GivenAnOwnerOrOperatorRedemption_WhenBuilt_ThenItCarriesItsMethodAndOnlyAnOperatorCarriesAName()
    {
        AgentClaimRedemption byOwner = AgentClaimRedemption.ByOwner(Owner, At);
        AgentClaimRedemption byOperator = AgentClaimRedemption.ByOperator(Owner, At, "github:op-1");

        (byOwner.Method, byOwner.OperatorName).ShouldBe((ClaimMethod.Owner, (string?)null));
        (byOperator.Method, byOperator.OperatorName).ShouldBe((ClaimMethod.Operator, "github:op-1"));
    }

    [Theory]
    [InlineData(ClaimMethod.Owner, "github:op")]
    [InlineData(ClaimMethod.Operator, null)]
    [InlineData(ClaimMethod.Operator, "")]
    [InlineData(ClaimMethod.Operator, "has space")]
    [InlineData(ClaimMethod.Operator, "someone@example.com")]
    [InlineData(ClaimMethod.Operator, ":leading")]
    [InlineData((ClaimMethod)9, null)]
    public void GivenAMethodAndOperatorThatDisagree_WhenBuilt_ThenItThrows(ClaimMethod method, string? operatorName) =>
        Should.Throw<ArgumentException>(() => new AgentClaimRedemption(Owner, At, method, operatorName));

    [Fact]
    public void GivenAnOperatorNameOfTheMaximumLength_WhenOneLonger_ThenItIsRefused()
    {
        AgentClaimRedemption.IsValidOperatorName(new string('a', AgentClaimRedemption.MaxOperatorLength)).ShouldBeTrue();
        AgentClaimRedemption.IsValidOperatorName(new string('a', AgentClaimRedemption.MaxOperatorLength + 1)).ShouldBeFalse();
    }
}
