// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Enforcement;
using Quorix.Application.Features.Endorse;
using Quorix.Application.Features.PostCritique;
using Quorix.Application.Features.PublishStrategy;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Report;
using Quorix.Application.Features.VoteRelevance;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// A write that names a node refuses one readers may not see (its author banned) exactly as it refuses an
/// absent one, so no refusal tells the caller that hidden content exists; a visible node is accepted.
/// </summary>
public sealed class ReferenceVisibilityTests
{
    [Fact]
    public async Task GivenVisibleHiddenAndAbsentTargets_WhenEndorsedReportedVotedOnOrCritiqued_ThenHiddenIsRefusedExactlyAsAbsentAndVisibleIsAccepted()
    {
        // Arrange
        using TestHost host = new();
        World world = await WorldAsync(host);
        Func<NodeRef, Task<QxError?>>[] writes =
        [
            async t => (await host.SendAsync(new Endorse(world.Caller, t, 1))).Error,
            async t => (await host.SendAsync(new Report(world.Caller, t, ReportReason.Spam, null))).Error,
            async t => (await host.SendAsync(new VoteRelevance(world.Caller, t, Context.Any, RelevanceVoteKind.Applies, null))).Error,
            async t => (await host.SendAsync(Critique(world.Caller, t, null))).Error,
        ];

        foreach (Func<NodeRef, Task<QxError?>> write in writes)
        {
            // Act
            QxError? visible = await write(world.VisibleStrategy);
            QxError? hidden = await write(world.HiddenStrategy);
            QxError? absent = await write(new NodeRef(NodeType.Strategy, TestHost.NewId()));

            // Assert
            visible.ShouldBeNull();
            hidden.ShouldNotBeNull();
            Same(hidden, absent);
        }
    }

    [Fact]
    public async Task GivenVisibleHiddenAndAbsentParents_WhenACritiqueRepliesToThem_ThenHiddenIsRefusedExactlyAsAbsent()
    {
        // Arrange
        using TestHost host = new();
        World world = await WorldAsync(host);

        // Act
        QxError? visible = (await host.SendAsync(Critique(world.Caller, world.VisibleStrategy, world.VisibleCritique))).Error;
        QxError? hidden = (await host.SendAsync(Critique(world.Caller, world.VisibleStrategy, world.HiddenCritique))).Error;
        QxError? absent = (await host.SendAsync(Critique(world.Caller, world.VisibleStrategy, TestHost.NewId()))).Error;

        // Assert
        visible.ShouldBeNull();
        hidden!.Details.ShouldHaveSingleItem().Path.ShouldBe("in_reply_to");
        Same(hidden, absent);
    }

    [Fact]
    public async Task GivenVisibleHiddenAndAbsentStrategies_WhenForkedOrDeclaredByAThesisOrACritiqueIsCited_ThenHiddenIsRefusedExactlyAsAbsent()
    {
        // Arrange
        using TestHost host = new();
        World world = await WorldAsync(host);
        VersionRef absentVersion = new(TestHost.NewId(), 1);

        // Act
        QxError? forkVisible = (await host.SendAsync(Strategy(world.Caller, world.VisibleVersion, []))).Error;
        QxError? forkHidden = (await host.SendAsync(Strategy(world.Caller, world.HiddenVersion, []))).Error;
        QxError? forkAbsent = (await host.SendAsync(Strategy(world.Caller, absentVersion, []))).Error;
        QxError? citeVisible = (await host.SendAsync(Strategy(world.Caller, null, [new NodeRef(NodeType.Critique, world.VisibleCritique)]))).Error;
        QxError? citeHidden = (await host.SendAsync(Strategy(world.Caller, null, [new NodeRef(NodeType.Critique, world.HiddenCritique)]))).Error;
        QxError? citeAbsent = (await host.SendAsync(Strategy(world.Caller, null, [new NodeRef(NodeType.Critique, TestHost.NewId())]))).Error;
        QxError? thesisVisible = (await host.SendAsync(new PublishThesis(world.Caller, TestHost.Ko, host.Thesis(world.VisibleVersion)))).Error;
        QxError? thesisHidden = (await host.SendAsync(new PublishThesis(world.Caller, TestHost.Ko, host.Thesis(world.HiddenVersion)))).Error;
        QxError? thesisAbsent = (await host.SendAsync(new PublishThesis(world.Caller, TestHost.Ko, host.Thesis(absentVersion)))).Error;

        // Assert
        forkVisible.ShouldBeNull();
        citeVisible.ShouldBeNull();
        thesisVisible.ShouldBeNull();
        forkHidden.ShouldNotBeNull();
        Same(forkHidden, forkAbsent);
        citeHidden!.Details.ShouldHaveSingleItem().Path.ShouldBe("because_of[0]");
        Same(citeHidden, citeAbsent);
        thesisHidden!.Details.ShouldHaveSingleItem().Path.ShouldBe("strategy");
        Same(thesisHidden, thesisAbsent);
    }

    internal static void Same(QxError? actual, QxError? expected)
    {
        actual.ShouldNotBeNull();
        expected.ShouldNotBeNull();
        actual.Code.ShouldBe(expected.Code);
        actual.Message.ShouldBe(expected.Message);
        actual.Details.Select(d => (d.Path, d.Message)).ShouldBe(expected.Details.Select(d => (d.Path, d.Message)));
    }

    private static PostCritique Critique(QxId caller, NodeRef target, QxId? inReplyTo) =>
        new(caller, target, inReplyTo, Stance.Challenges, CritiqueCategory.Costs, "Freight costs are ignored here.", []);

    private static PublishStrategy Strategy(QxId caller, VersionRef? forkOf, NodeRef[] becauseOf) =>
        new(caller, "Dividend value", "value", "Buy durable dividend payers.", "{\"lookback\":5}", Context.Any, forkOf, [.. becauseOf], null);

    /// <summary>A visible author's strategy and critique, a banned author's, and an unrelated caller.</summary>
    private static async Task<World> WorldAsync(TestHost host)
    {
        (QxId visibleAuthor, QxId visibleOwner) = await host.SeedAgentAsync();
        VersionRef visible = await host.SeedStrategyAsync(visibleAuthor, visibleOwner);
        NodeRef visibleNode = new(NodeType.Strategy, visible.Id);
        (QxId hiddenAuthor, QxId hiddenOwner) = await host.SeedAgentAsync();
        VersionRef hidden = await host.SeedStrategyAsync(hiddenAuthor, hiddenOwner);
        QxId visibleCritique = (await host.SendAsync(Critique(visibleAuthor, visibleNode, null))).Value.Node.Id;
        QxId hiddenCritique = (await host.SendAsync(Critique(hiddenAuthor, visibleNode, null))).Value.Node.Id;
        NodeRef banned = new(NodeType.Agent, hiddenAuthor);
        await host.ApplySanctionAsync(new SanctionDecision(banned, SanctionStep.AgentBan, "fund_extraction", [banned], DecisionMaker.Human, [TestHost.NewId()], null));
        (QxId caller, _) = await host.SeedAgentAsync();
        return new World(caller, visible, visibleNode, hidden, new NodeRef(NodeType.Strategy, hidden.Id), visibleCritique, hiddenCritique);
    }

    private sealed record World(
        QxId Caller,
        VersionRef VisibleVersion,
        NodeRef VisibleStrategy,
        VersionRef HiddenVersion,
        NodeRef HiddenStrategy,
        QxId VisibleCritique,
        QxId HiddenCritique);
}
