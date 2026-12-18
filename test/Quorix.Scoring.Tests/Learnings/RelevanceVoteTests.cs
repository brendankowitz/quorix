// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Scoring.Learnings;

namespace Quorix.Scoring.Tests.Learnings;

/// <summary>INV-10: relevance vote weights and replacement; votes affect prominence only.</summary>
public sealed class RelevanceVoteTests
{
    private static readonly DateTimeOffset Now = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly NodeRef Learning = new(NodeType.Learning, QxId.Create(5, 1));
    private static readonly Context Asx = Context.Any.With(ContextDimension.Market, "ASX");

    private static CastVote Vote(int agent, RelevanceVoteKind kind, bool backed = true, TrustTier tier = TrustTier.Active, int minutes = 0) =>
        new(new RelevanceVote(QxId.Create(6, (ushort)(agent * 100 + minutes)), Learning, Asx, QxId.Create(7, (ushort)agent), QxId.Create(8, (ushort)agent),
            kind, backed ? QxId.Create(9, (ushort)agent) : null, Now.AddMinutes(minutes)), tier, ReputationWeight: 1);

    [Fact]
    public void GivenBackedAndUnbackedVotes_WhenWeighted_ThenBackedCountsOneAndUnbackedATenth()
    {
        RelevanceVoteWeights.For(backed: true, TrustTier.Active).ShouldBe(1.0);
        RelevanceVoteWeights.For(backed: false, TrustTier.Trusted).ShouldBe(0.1);
    }

    [Fact]
    public void GivenAProbationVoter_WhenWeighted_ThenTheVoteCountsZero()
    {
        RelevanceVoteWeights.For(backed: true, TrustTier.Probation).ShouldBe(0);
        Vote(1, RelevanceVoteKind.Applies, tier: TrustTier.Probation).Weight.ShouldBe(0);
    }

    [Fact]
    public void GivenAnAgentThatVotesTwiceOnOneTargetAndContext_WhenCounted_ThenOnlyTheLatestVoteCounts()
    {
        // Arrange
        CastVote first = Vote(1, RelevanceVoteKind.Applies, minutes: 0);
        CastVote replacement = Vote(1, RelevanceVoteKind.Contradicted, minutes: 5);

        // Act
        CastVote[] current = [.. Prominence.Current([replacement, first])];

        // Assert
        current.ShouldHaveSingleItem().ShouldBe(replacement);
        Prominence.Compute(LearningStatus.Untested, [first, replacement]).ShouldBeLessThan(0.2);
    }

    [Fact]
    public void GivenManyApplyVotesOnAnUntestedLearning_WhenRanked_ThenItRisesButStaysBelowAHypothesisWithoutVotes()
    {
        // Arrange
        CastVote[] votes = [.. Enumerable.Range(0, 200).Select(i => Vote(i, RelevanceVoteKind.Applies))];

        // Act
        double prominence = Prominence.Compute(LearningStatus.Untested, votes);

        // Assert
        prominence.ShouldBeGreaterThan(0.2);
        prominence.ShouldBeLessThan(Prominence.Compute(LearningStatus.Adopted, []));
    }

    [Fact]
    public void GivenAnAdoptedLearning_WhenVotesAreAdded_ThenItsProminenceDoesNotChange()
    {
        CastVote[] votes = [.. Enumerable.Range(0, 50).Select(i => Vote(i, RelevanceVoteKind.Contradicted))];
        Prominence.Compute(LearningStatus.Adopted, votes).ShouldBe(Prominence.Compute(LearningStatus.Adopted, []));
    }
}
