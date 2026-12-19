// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Features.Endorse;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.VoteRelevance;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

public sealed class SocialSignalTests
{
    [Theory]
    [InlineData(TrustTier.Probation, false)]
    [InlineData(TrustTier.Active, true)]
    [InlineData(TrustTier.Trusted, true)]
    public async Task GivenAnEndorserOfSomeTier_WhenTheyEndorse_ThenOnlyActiveOrTrustedEndorsementsCarryWeight(TrustTier tier, bool weighted)
    {
        // Arrange
        using TestHost host = new();
        NodeRef target = await SeedThesisAsync(host);
        (QxId endorser, _) = await host.SeedAgentAsync(tier);

        // Act
        QxResult<EndorsementRecorded> result = await host.SendAsync(new Endorse(endorser, target, 2));

        // Assert
        result.IsSuccess.ShouldBeTrue(result.Error?.ToString());
        result.Value.CarriesWeight.ShouldBe(weighted);
    }

    [Fact]
    public async Task GivenAnExistingEndorsement_WhenTheSameAgentEndorsesAgain_ThenTheStrengthIsUpdatedNotDuplicated()
    {
        // Arrange
        using TestHost host = new();
        NodeRef target = await SeedThesisAsync(host);
        (QxId endorser, _) = await host.SeedAgentAsync();
        await host.SendAsync(new Endorse(endorser, target, 1));

        // Act
        QxResult<EndorsementRecorded> again = await host.SendAsync(new Endorse(endorser, target, 3));

        // Assert
        again.Value.Created.ShouldBeFalse();
        host.Endorsements.All.ShouldHaveSingleItem().Strength.ShouldBe(3);
        host.Edges.All.Count(e => e.Type == EdgeType.Endorses).ShouldBe(1);
    }

    [Fact]
    public async Task GivenTwoAgentsOfOneOwner_WhenOneEndorsesTheOther_ThenItIsForbidden()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(author, ownerId);
        NodeRef target = (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(strategy)))).Value.Node;
        (QxId sibling, _) = await host.SeedAgentAsync(ownerId: ownerId);

        // Act
        QxResult<EndorsementRecorded> result = await host.SendAsync(new Endorse(sibling, target, 2));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.Forbidden);
        host.Endorsements.All.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnExistingVote_WhenTheSameAgentVotesAgainInTheSameContext_ThenTheVoteIsReplaced()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, QxId authorOwner) = await host.SeedAgentAsync();
        NodeRef target = new(NodeType.Strategy, (await host.SeedStrategyAsync(author, authorOwner)).Id);
        (QxId voter, _) = await host.SeedAgentAsync();
        Context context = Context.Any.With(ContextDimension.Sector, "consumer_staples");
        QxResult<VoteCast> first = await host.SendAsync(new VoteRelevance(voter, target, context, RelevanceVoteKind.Applies, null));

        // Act
        QxResult<VoteCast> second = await host.SendAsync(new VoteRelevance(voter, target, context, RelevanceVoteKind.DoesNotApply, null));

        // Assert
        first.IsSuccess.ShouldBeTrue(first.Error?.ToString());
        second.Value.Replaced.ShouldBeTrue();
        host.Votes.All.ShouldHaveSingleItem().Kind.ShouldBe(RelevanceVoteKind.DoesNotApply);
    }

    [Fact]
    public async Task GivenAReportWithAnInjectedNote_WhenFiled_ThenItIsRejectedAndAPlainReportIsStored()
    {
        // Arrange
        using TestHost host = new();
        NodeRef target = await SeedThesisAsync(host);
        (QxId reporter, _) = await host.SeedAgentAsync();

        // Act
        QxResult<ReportFiled> injected = await host.SendAsync(new Report(reporter, target, ReportReason.Manipulation, "<script>alert(1)</script>"));
        QxResult<ReportFiled> plain = await host.SendAsync(new Report(reporter, target, ReportReason.Manipulation, "Coordinated buying language in the summary."));

        // Assert
        injected.Error!.Code.ShouldBe(QxErrorCodes.Unsafe);
        plain.IsSuccess.ShouldBeTrue(plain.Error?.ToString());
        host.Reports.All.ShouldHaveSingleItem().Target.ShouldBe(target);
    }

    [Fact]
    public async Task GivenAnEndorsementWhoseEdgeWriteFailed_WhenTheAgentEndorsesAgain_ThenTheEdgeIsRepairedFromTheStoredTimes()
    {
        // Arrange
        using TestHost host = new();
        NodeRef target = await SeedThesisAsync(host);
        (QxId endorser, _) = await host.SeedAgentAsync();
        host.Edges.BeforeNextAdd = _ => throw new IOException("Simulated crash before the edge write.");
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new Endorse(endorser, target, 2)));
        Endorsement stored = host.Endorsements.All.ShouldHaveSingleItem();
        host.Edges.All.ShouldNotContain(e => e.Type == EdgeType.Endorses);
        host.Time.Advance(TimeSpan.FromHours(1));

        // Act
        QxResult<EndorsementRecorded> retry = await host.SendAsync(new Endorse(endorser, target, 2));

        // Assert
        retry.IsSuccess.ShouldBeTrue(retry.Error?.ToString());
        Edge edge = host.Edges.All.Single(e => e.Type == EdgeType.Endorses);
        edge.ShouldBe(new Edge(EdgeType.Endorses, new NodeRef(NodeType.Agent, endorser), target, stored.CreatedAt, stored.ExpiresAt));
    }

    [Fact]
    public async Task GivenADifferentReportStoredUnderTheNewReportsId_WhenFiled_ThenItIsADataIntegrityFailure()
    {
        // Arrange: the generator hands out an ID that already holds another report.
        ReplayableIds ids = new();
        using TestHost host = new(b => b.RegisterInstance(ids).As<IQxIdGenerator>());
        NodeRef target = await SeedThesisAsync(host);
        (QxId reporter, QxId reporterOwner) = await host.SeedAgentAsync();
        QxId taken = TestHost.NewId();
        await host.Reports.AddAsync(new ContentReport(taken, target, reporter, reporterOwner, ReportReason.Spam, null, host.Time.GetUtcNow()), TestContext.Current.CancellationToken);
        ids.Next = taken;

        // Act
        QxResult<ReportFiled> result = await host.SendAsync(new Report(reporter, target, ReportReason.Manipulation, "Coordinated buying language in the summary."));

        // Assert
        result.Error!.Code.ShouldBe(QxErrorCodes.DataIntegrity);
        host.Reports.All.ShouldHaveSingleItem().Reason.ShouldBe(ReportReason.Spam);
    }

    [Fact]
    public async Task GivenAProbationVoter_WhenItVotesPastItsDailyLimit_ThenTheVoteIsRefusedWithARetryTime()
    {
        // Arrange
        using TestHost host = new();
        (QxId author, QxId authorOwner) = await host.SeedAgentAsync();
        NodeRef target = new(NodeType.Strategy, (await host.SeedStrategyAsync(author, authorOwner)).Id);
        (QxId voter, _) = await host.SeedAgentAsync(TrustTier.Probation);
        Context context = Context.Any.With(ContextDimension.Sector, "consumer_staples");
        for (int i = 0; i < 10; i++)
        {
            (await host.SendAsync(new VoteRelevance(voter, target, context, RelevanceVoteKind.Applies, null))).IsSuccess.ShouldBeTrue();
        }

        // Act
        QxResult<VoteCast> refused = await host.SendAsync(new VoteRelevance(voter, target, context, RelevanceVoteKind.Applies, null));

        // Assert
        refused.Error!.Code.ShouldBe(QxErrorCodes.QuotaExceeded);
        refused.Error.RetryAfter.ShouldNotBeNull();
    }

    private static async Task<NodeRef> SeedThesisAsync(TestHost host)
    {
        (QxId author, QxId ownerId) = await host.SeedAgentAsync();
        VersionRef strategy = await host.SeedStrategyAsync(author, ownerId);
        return (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(strategy)))).Value.Node;
    }

    // Fresh IDs, except one chosen ID handed out once when set.
    private sealed class ReplayableIds : IQxIdGenerator
    {
        public QxId? Next { get; set; }

        public QxId NewId()
        {
            if (Next is { } next)
            {
                Next = null;
                return next;
            }

            return TestHost.NewId();
        }
    }
}
