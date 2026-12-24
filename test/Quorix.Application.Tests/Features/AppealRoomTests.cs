// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Features;

public sealed class AppealRoomTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(29, false)]
    [InlineData(30.5, false)]
    [InlineData(31.5, true)]
    public void GivenASanctionOfSomeDaysAgo_WhenOneRowIsLeft_ThenItIsFreeOnlyWhenNoMachineTakesTheAppealAnyMore(double daysAgo, bool fits)
    {
        NodeRef agent = new(NodeType.Agent, TestHost.NewId());
        EnforcementAction sanction = new(TestHost.NewId(), agent, SanctionStep.Suspension, "spam", [agent], DecisionMaker.Human, [TestHost.NewId()], Now.AddDays(-daysAgo), Now.AddDays(1 - daysAgo), AppealState.None, null);
        EnforcementAction notice = sanction with { Step = SanctionStep.Notice, EndsAt = null };
        EnforcementAction[] history = [sanction, .. Enumerable.Range(0, EnforcementHistory.MaxActions - AppealRoom.Spare - 2).Select(_ => notice with { Id = TestHost.NewId() })];

        AppealRoom.Fits(history, 1, Now).ShouldBe(fits);
    }
}
