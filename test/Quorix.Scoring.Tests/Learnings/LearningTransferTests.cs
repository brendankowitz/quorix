// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Scoring.Learnings;

namespace Quorix.Scoring.Tests.Learnings;

public sealed class LearningTransferTests
{
    private static readonly string[] Markets = ["US", "ASX", "LSE", "TSX", "JPX"];

    private static Context Unrelated(int i) => Context.Any
        .With(ContextDimension.Market, $"m{i}").With(ContextDimension.AssetClass, $"a{i}")
        .With(ContextDimension.Sector, $"s{i}").With(ContextDimension.Horizon, $"h{i}");

    [Fact]
    public void GivenAdoptionInFiveUnrelatedContexts_WhenChecked_ThenTheLearningIsGeneral()
    {
        LearningTransfer.IsGeneral([.. Enumerable.Range(0, 5).Select(Unrelated)]).ShouldBeTrue();
    }

    [Fact]
    public void GivenAdoptionInFiveNeighbouringMarkets_WhenChecked_ThenTheLearningIsNotGeneral()
    {
        Context[] markets = [.. Markets.Select(m => Context.Any.With(ContextDimension.Market, m).With(ContextDimension.Sector, "consumer_staples"))];

        LearningTransfer.IsGeneral(markets).ShouldBeFalse();
    }

    [Fact]
    public void GivenFourUnrelatedAndManyNeighbouringContexts_WhenChecked_ThenTheLearningIsNotGeneral()
    {
        Context[] contexts = [.. Enumerable.Range(0, 4).Select(Unrelated), .. Enumerable.Range(0, 10).Select(i => Unrelated(0).With(ContextDimension.Regime, $"r{i}"))];
        LearningTransfer.IsGeneral(contexts).ShouldBeFalse();
    }

    [Fact]
    public void GivenAdoptionInUsConsumerStaples_WhenAsxConsumerStaplesIsUntested_ThenItIsAssumedToTransfer()
    {
        // Arrange
        Context us = Context.Any.With(ContextDimension.Market, "US").With(ContextDimension.Sector, "consumer_staples");
        Context asx = Context.Any.With(ContextDimension.Market, "ASX").With(ContextDimension.Sector, "consumer_staples");

        // Act / Assert
        LearningTransfer.IsAssumedToTransfer(asx, [us]).ShouldBeTrue();
        LearningTransfer.IsAssumedToTransfer(Unrelated(1), [us]).ShouldBeFalse();
    }

    [Fact]
    public void GivenManyAdoptedContexts_WhenChecked_ThenTheBoundedSearchStillFindsFiveUnrelatedOnes()
    {
        // Arrange: 200 near-identical contexts first, then five unrelated ones far past the exact-search bound.
        Context[] contexts =
        [
            .. Enumerable.Range(0, 200).Select(i => Unrelated(0).With(ContextDimension.Regime, $"r{i}")),
            .. Enumerable.Range(1, 5).Select(Unrelated),
        ];

        // Act / Assert
        LearningTransfer.IsGeneral(contexts).ShouldBeTrue();
    }
}
