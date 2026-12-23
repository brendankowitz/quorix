// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The <see cref="IEdgeStore"/>, <see cref="IVoteStore"/> and <see cref="IEndorsementStore"/> contracts
/// (INV-11: one vote per agent, target and context; one endorsement per agent and target).
/// </summary>
public abstract class GraphStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenEdge_WhenAddedTwice_ThenOneCopyWithTheFirstTimeIsReadableFromBothEnds()
    {
        // Arrange
        NodeRef thesis = new(NodeType.Thesis, Samples.NewId());
        NodeRef strategy = new(NodeType.Strategy, Samples.NewId());
        Edge edge = new(EdgeType.Applies, thesis, strategy, Samples.Now, null);

        // Act
        await Storage.Edges.AddAsync(edge, Ct);
        await Storage.Edges.AddAsync(edge with { CreatedAt = Samples.Now.AddDays(1) }, Ct);

        // Assert
        (await Storage.Edges.ListOutgoingAsync(thesis, null, 10, null, Ct)).Items.ShouldBe([edge]);
        (await Storage.Edges.ListIncomingAsync(strategy, null, 10, null, Ct)).Items.ShouldBe([edge]);
    }

    [Fact]
    public async Task GivenConcurrentAddsOfOneEdgeWithDifferentTimes_WhenTheyRace_ThenBothEndsHoldTheSameSingleCopy()
    {
        // Arrange
        NodeRef learning = new(NodeType.Learning, Samples.NewId());
        NodeRef retrospective = new(NodeType.Retrospective, Samples.NewId());
        Edge[] attempts = [.. Enumerable.Range(0, 12).Select(i => new Edge(EdgeType.DerivedFrom, learning, retrospective, Samples.Now.AddSeconds(i), null))];

        // Act
        await Task.WhenAll(attempts.Select(e => Task.Run(() => Storage.Edges.AddAsync(e, Ct), Ct)));

        // Assert
        Edge outgoing = (await Storage.Edges.ListOutgoingAsync(learning, null, 10, null, Ct)).Items.ShouldHaveSingleItem();
        Edge incoming = (await Storage.Edges.ListIncomingAsync(retrospective, null, 10, null, Ct)).Items.ShouldHaveSingleItem();
        incoming.ShouldBe(outgoing);
        attempts.ShouldContain(outgoing);
    }

    [Fact]
    public async Task GivenEdgesOfSeveralTypes_WhenListedWithAndWithoutATypeInPages_ThenTheFilterAndPagesHold()
    {
        // Arrange
        NodeRef thesis = new(NodeType.Thesis, Samples.NewId());
        List<Edge> asserts = [.. Enumerable.Range(0, 3).Select(_ => new Edge(EdgeType.Asserts, thesis, new NodeRef(NodeType.Claim, Samples.NewId()), Samples.Now, null))];
        Edge applies = new(EdgeType.Applies, thesis, new NodeRef(NodeType.Strategy, Samples.NewId()), Samples.Now, null);
        Edge contradicts = new(EdgeType.Contradicts, thesis, new NodeRef(NodeType.Thesis, Samples.NewId()), Samples.Now, null);
        Edge endorsement = new(EdgeType.Endorses, new NodeRef(NodeType.Agent, Samples.NewId()), thesis, Samples.Now, Samples.Now.AddDays(180));
        foreach (Edge edge in asserts.Append(applies).Append(contradicts).Append(endorsement))
        {
            await Storage.Edges.AddAsync(edge, Ct);
        }

        // Act
        List<Edge> all = await Equivalence.ReadAllAsync(t => Storage.Edges.ListOutgoingAsync(thesis, null, 2, t, Ct));
        List<Edge> claims = await Equivalence.ReadAllAsync(t => Storage.Edges.ListOutgoingAsync(thesis, EdgeType.Asserts, 1, t, Ct));
        List<Edge> incoming = await Equivalence.ReadAllAsync(t => Storage.Edges.ListIncomingAsync(thesis, EdgeType.Endorses, 5, t, Ct));

        // Assert
        all.ShouldBe([applies, .. asserts.OrderBy(e => e.To.ToString(), StringComparer.Ordinal), contradicts]);
        claims.ShouldBe(asserts.OrderBy(e => e.To.ToString(), StringComparer.Ordinal));
        incoming.ShouldBe([endorsement]);
    }

    [Fact]
    public async Task GivenAnEdgeFromANodeOfTheWrongType_WhenEdgesAreListedByRow_ThenItIsNullAndTheRestIsListed()
    {
        // Arrange: a learning cannot fork a strategy.
        NodeRef strategy = new(NodeType.Strategy, Samples.NewId());
        Edge[] sound = [.. Enumerable.Range(0, 2).Select(_ => new Edge(EdgeType.Forks, new NodeRef(NodeType.Strategy, Samples.NewId()), strategy, Samples.Now, null))];
        foreach (Edge edge in sound.Append(sound[0] with { From = new NodeRef(NodeType.Learning, Samples.NewId()) }))
        {
            await Storage.Edges.AddAsync(edge, Ct);
        }

        // Act
        List<Edge?> listed = await Equivalence.ReadAllAsync(t => Storage.Edges.ListIncomingRowsAsync(strategy, EdgeType.Forks, 2, t, Ct));

        // Assert
        listed.Count.ShouldBe(3);
        listed.OfType<Edge>().ShouldBe(sound.OrderBy(e => e.From.ToString(), StringComparer.Ordinal));
    }

    [Fact]
    public async Task GivenAnEdgeToANodeOfTheWrongType_WhenOutgoingEdgesAreListedByRow_ThenItIsNullAndTheRestIsListed()
    {
        // Arrange: a strategy cannot be forked from a learning. An edge of another type is not listed.
        NodeRef strategy = new(NodeType.Strategy, Samples.NewId());
        Edge[] sound = [.. Enumerable.Range(0, 2).Select(_ => new Edge(EdgeType.Forks, strategy, new NodeRef(NodeType.Strategy, Samples.NewId()), Samples.Now, null))];
        NodeRef learning = new(NodeType.Learning, Samples.NewId());
        foreach (Edge edge in (Edge[])[.. sound, sound[0] with { To = learning }, sound[0] with { Type = EdgeType.BecauseOf, To = learning }])
        {
            await Storage.Edges.AddAsync(edge, Ct);
        }

        // Act
        List<Edge?> listed = await Equivalence.ReadAllAsync(t => Storage.Edges.ListOutgoingRowsAsync(strategy, EdgeType.Forks, 2, t, Ct));

        // Assert
        listed.Count.ShouldBe(3);
        listed.OfType<Edge>().ShouldBe(sound.OrderBy(e => e.To.ToString(), StringComparer.Ordinal));
    }

    [Fact]
    public async Task GivenManyVotesForOneKeyAtOnce_WhenInserted_ThenExactlyOneIsStored()
    {
        // Arrange
        NodeRef target = new(NodeType.Learning, Samples.NewId());
        Context context = Samples.ContextWith(Samples.NewTag());
        QxId agent = Samples.NewId();
        RelevanceVote[] votes = [.. Enumerable.Range(0, 16).Select(_ => Samples.Vote(target, context, agent))];

        // Act
        bool[] inserted = await Task.WhenAll(votes.Select(v => Task.Run(() => Storage.Votes.TryInsertAsync(v, Ct), Ct)));

        // Assert
        inserted.Count(i => i).ShouldBe(1);
        RelevanceVote winner = votes[Array.IndexOf(inserted, true)];
        (await Storage.Votes.GetAsync(winner.Key, Ct))!.Value.ShouldBeEquivalentJson(winner);
    }

    [Fact]
    public async Task GivenVote_WhenReplacedWithFreshAndStaleTokens_ThenOnlyTheFreshTokenWritesAndOneVotePerAgentIsListed()
    {
        // Arrange
        NodeRef target = new(NodeType.Strategy, Samples.NewId());
        Context context = Samples.ContextWith(Samples.NewTag());
        RelevanceVote first = Samples.Vote(target, context, Samples.NewId());
        RelevanceVote other = Samples.Vote(target, context, Samples.NewId(), RelevanceVoteKind.DoesNotApply);
        await Storage.Votes.TryInsertAsync(first, Ct);
        await Storage.Votes.TryInsertAsync(other, Ct);
        await Storage.Votes.TryInsertAsync(Samples.Vote(target, Samples.ContextWith(Samples.NewTag()), first.AgentId), Ct);
        VersionToken token = (await Storage.Votes.GetAsync(first.Key, Ct))!.Version;
        RelevanceVote recast = first with { Id = Samples.NewId(), Kind = RelevanceVoteKind.Contradicted, BackedBy = null, CastAt = Samples.Now.AddDays(1) };

        // Act
        bool insertedAgain = await Storage.Votes.TryInsertAsync(recast, Ct);
        ConditionalWriteResult replaced = await Storage.Votes.ReplaceAsync(recast, token, Ct);
        ConditionalWriteResult stale = await Storage.Votes.ReplaceAsync(first, token, Ct);
        ConditionalWriteResult missing = await Storage.Votes.ReplaceAsync(Samples.Vote(target, context, Samples.NewId()), token, Ct);
        List<RelevanceVote> listed = await Equivalence.ReadAllAsync(t => Storage.Votes.ListAsync(target, context.Hash, 1, t, Ct));

        // Assert
        insertedAgain.ShouldBeFalse();
        replaced.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        missing.Status.ShouldBe(ConditionalWriteStatus.NotFound);
        listed.Count.ShouldBe(2);
        listed.Single(v => v.AgentId == first.AgentId).ShouldBeEquivalentJson(recast);
    }

    [Fact]
    public async Task GivenManyEndorsementsOfOneTargetByOneAgentAtOnce_WhenAdded_ThenExactlyOneIsStored()
    {
        // Arrange
        NodeRef target = new(NodeType.Thesis, Samples.NewId());
        QxId agent = Samples.NewId();
        Endorsement[] endorsements = [.. Enumerable.Range(0, 16).Select(i => Samples.Endorsement(target, agent, (i % 3) + 1))];

        // Act
        bool[] added = await Task.WhenAll(endorsements.Select(e => Task.Run(() => Storage.Endorsements.TryAddAsync(e, Ct), Ct)));

        // Assert
        added.Count(a => a).ShouldBe(1);
        (await Storage.Endorsements.GetAsync(target, agent, Ct))!.Value.ShouldBe(endorsements[Array.IndexOf(added, true)]);
    }

    [Fact]
    public async Task GivenEndorsement_WhenOnlyItsStrengthChanges_ThenTheUpdateWritesAndKeepsItsCreationTime()
    {
        // Arrange
        Endorsement endorsement = Samples.Endorsement(new NodeRef(NodeType.Critique, Samples.NewId()), strength: 1);
        await Storage.Endorsements.TryAddAsync(endorsement, Ct);
        VersionToken token = (await Storage.Endorsements.GetAsync(endorsement.Target, endorsement.AgentId, Ct))!.Version;

        // Act
        ConditionalWriteResult updated = await Storage.Endorsements.UpdateAsync(endorsement with { Strength = 3 }, token, Ct);
        ConditionalWriteResult stale = await Storage.Endorsements.UpdateAsync(endorsement with { Strength = 2 }, token, Ct);
        ConditionalWriteResult missing = await Storage.Endorsements.UpdateAsync(Samples.Endorsement(endorsement.Target), token, Ct);

        // Assert
        updated.Status.ShouldBe(ConditionalWriteStatus.Updated);
        stale.Status.ShouldBe(ConditionalWriteStatus.PreconditionFailed);
        missing.Status.ShouldBe(ConditionalWriteStatus.NotFound);
        Versioned<Endorsement>? stored = await Storage.Endorsements.GetAsync(endorsement.Target, endorsement.AgentId, Ct);
        stored!.Value.ShouldBe(endorsement with { Strength = 3 });
        stored.Version.ShouldBe(updated.Version!.Value);
    }

    [Fact]
    public async Task GivenEndorsement_WhenAnUpdateChangesMoreThanItsStrength_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        Endorsement endorsement = Samples.Endorsement(new NodeRef(NodeType.Thesis, Samples.NewId()), strength: 1);
        await Storage.Endorsements.TryAddAsync(endorsement, Ct);
        VersionToken token = (await Storage.Endorsements.GetAsync(endorsement.Target, endorsement.AgentId, Ct))!.Version;

        // Act
        Func<Task> extend = () => Storage.Endorsements.UpdateAsync(endorsement with { Strength = 2, CreatedAt = Samples.Now.AddDays(90) }, token, Ct);
        Func<Task> reown = () => Storage.Endorsements.UpdateAsync(endorsement with { OwnerId = Samples.NewId() }, token, Ct);

        // Assert
        await extend.ShouldThrowAsync<ArgumentException>();
        await reown.ShouldThrowAsync<ArgumentException>();
        Versioned<Endorsement>? stored = await Storage.Endorsements.GetAsync(endorsement.Target, endorsement.AgentId, Ct);
        stored!.Value.ShouldBe(endorsement);
        stored.Version.ShouldBe(token);
    }

    [Fact]
    public async Task GivenEndorsementsOfATarget_WhenListedInPages_ThenEveryAgentsEndorsementIsListedOnce()
    {
        // Arrange
        NodeRef target = new(NodeType.Learning, Samples.NewId());
        List<Endorsement> endorsements = [.. Enumerable.Range(0, 5).Select(_ => Samples.Endorsement(target))];
        foreach (Endorsement endorsement in endorsements)
        {
            await Storage.Endorsements.TryAddAsync(endorsement, Ct);
        }

        // Act
        List<Endorsement> listed = await Equivalence.ReadAllAsync(t => Storage.Endorsements.ListAsync(target, 2, t, Ct));

        // Assert
        listed.ShouldBe(endorsements.OrderBy(e => e.AgentId));
    }

    [Theory]
    [InlineData("not a token!")]
    [InlineData("%%%")]
    public async Task GivenAMalformedContinuationToken_WhenListing_ThenItIsRejected(string token)
    {
        NodeRef node = new(NodeType.Thesis, Samples.NewId());
        await Should.ThrowAsync<ArgumentException>(() => Storage.Edges.ListOutgoingAsync(node, null, 5, token, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Storage.Endorsements.ListAsync(node, 5, token, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Storage.Owners.ListAgentsAsync(Samples.NewId(), 5, token, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Storage.Theses.ListByAgentAsync(Samples.NewId(), 5, token, Ct));
    }
}
