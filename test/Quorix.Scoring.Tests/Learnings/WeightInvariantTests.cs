// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Scoring.Learnings;

namespace Quorix.Scoring.Tests.Learnings;

public sealed class WeightInvariantTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static RetroEvidence Evidence(double weight) => new(
        TestIds.Of(3, 1), TestIds.Of(1, 1), InstrumentRef.Create("NYSE", "KO"), EvidenceStance.Supports, weight, Now);

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void GivenAnInvalidEvidenceWeight_WhenSetThroughTheConstructorOrAWithExpression_ThenItIsRejected(double weight)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => Evidence(weight));
        Should.Throw<ArgumentOutOfRangeException>(() => Evidence(1) with { Weight = weight });
    }
}
