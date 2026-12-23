// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IContentStore"/> contract.</summary>
public abstract class ContentStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private IContentStore Store => Storage.Content;

    [Fact]
    public async Task GivenCritique_WhenPublishedReplayedAndChanged_ThenItRoundTripsReplaysAndRefusesTheChange()
    {
        // Arrange
        Critique critique = Samples.Critique(new NodeRef(NodeType.Thesis, Samples.NewId())) with { InReplyTo = Samples.NewId() };

        // Act
        WriteOutcome created = await Store.PublishCritiqueAsync(critique, Samples.Hash("c"), Ct);
        (await Store.GetCritiqueHashAsync(critique.Id, Ct)).ShouldBe(Samples.Hash("c"));
        (await Store.GetCritiqueHashAsync(Samples.NewId(), Ct)).ShouldBeNull();
        WriteOutcome replay = await Store.PublishCritiqueAsync(critique, Samples.Hash("c"), Ct);
        WriteOutcome changed = await Store.PublishCritiqueAsync(critique with { Claim = "Changed." }, Samples.Hash("c2"), Ct);

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        (await Store.GetCritiqueAsync(critique.Id, Ct)).ShouldBeEquivalentJson<Critique?>(critique);
        (await Store.GetCritiqueAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenCritiquesOfSeveralTargets_WhenListedForOneTarget_ThenOnlyItsCritiquesComeOldestFirst()
    {
        // Arrange
        NodeRef target = new(NodeType.Strategy, Samples.NewId());
        List<Critique> critiques = [.. Enumerable.Range(0, 4).Select(_ => Samples.Critique(target))];
        foreach (Critique critique in critiques.AsEnumerable().Reverse())
        {
            await Store.PublishCritiqueAsync(critique, Samples.Hash(critique.Id.ToString()), Ct);
        }

        await Store.PublishCritiqueAsync(Samples.Critique(new NodeRef(NodeType.Strategy, Samples.NewId())), Samples.Hash("other"), Ct);

        // Act
        List<Critique> listed = [.. (await Equivalence.ReadAllAsync(t => Store.ListCritiquesAsync(target, 3, t, Ct))).Select(l => l.Entry!.Item)];

        // Assert
        listed.Select(c => c.Id).ShouldBe(critiques.Select(c => c.Id));
    }

    [Fact]
    public async Task GivenAListedCritique_WhenItIsPublishedAgain_ThenItsListedTimeDoesNotMove()
    {
        // Arrange: a replay republishes the same critique, which repairs (or here, re-writes) its listing.
        NodeRef target = new(NodeType.Thesis, Samples.NewId());
        Critique critique = Samples.Critique(target);
        await Store.PublishCritiqueAsync(critique, Samples.Hash(critique.Id.ToString()), Ct);
        Listed<Critique> first = (await Store.ListCritiquesAsync(target, 10, null, Ct)).Items.ShouldHaveSingleItem().Entry.ShouldNotBeNull();
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);

        // Act
        await Store.PublishCritiqueAsync(critique, Samples.Hash(critique.Id.ToString()), Ct);
        Listed<Critique> again = (await Store.ListCritiquesAsync(target, 10, null, Ct)).Items.ShouldHaveSingleItem().Entry.ShouldNotBeNull();

        // Assert
        again.ListedAt.ShouldBe(first.ListedAt);
    }

    [Fact]
    public async Task GivenRetrospectivesOfTwoVersions_WhenListedForTheThesis_ThenBothComeBackOldestFirst()
    {
        // Arrange
        QxId thesis = Samples.NewId();
        Retrospective first = Samples.Retrospective(new VersionRef(thesis, 1));
        Retrospective second = Samples.Retrospective(new VersionRef(thesis, 2));

        // Act
        WriteOutcome created = await Store.PublishRetrospectiveAsync(first, Samples.Hash("r1"), Ct);
        (await Store.GetRetrospectiveHashAsync(first.Id, Ct)).ShouldBe(Samples.Hash("r1"));
        (await Store.GetRetrospectiveHashAsync(Samples.NewId(), Ct)).ShouldBeNull();
        WriteOutcome replay = await Store.PublishRetrospectiveAsync(first, Samples.Hash("r1"), Ct);
        WriteOutcome changed = await Store.PublishRetrospectiveAsync(first with { Body = "Other." }, Samples.Hash("r1b"), Ct);
        await Store.PublishRetrospectiveAsync(second, Samples.Hash("r2"), Ct);
        await Store.PublishRetrospectiveAsync(Samples.Retrospective(new VersionRef(Samples.NewId(), 1)), Samples.Hash("r3"), Ct);

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        (await Store.GetRetrospectiveAsync(first.Id, Ct)).ShouldBeEquivalentJson<Retrospective?>(first);
        List<Retrospective> listed = await Equivalence.ReadAllAsync(t => Store.ListRetrospectivesAsync(thesis, 1, t, Ct));
        listed.Select(r => r.Id).ShouldBe([first.Id, second.Id]);
        (await Equivalence.ReadAllAsync(t => Store.ListRetrospectiveIdsAsync(thesis, 1, t, Ct))).ShouldBe([first.Id, second.Id]);
    }

    [Fact]
    public async Task GivenRetrospectivesRacingForOneThesisVersion_WhenReserved_ThenExactlyOneWinsWholeAndNothingIsPublished()
    {
        for (int round = 0; round < 5; round++)
        {
            // Arrange
            QxId thesis = Samples.NewId();
            VersionRef version = new(thesis, 1);
            List<Retrospective> rivals = [.. Enumerable.Range(0, 6).Select(i => Samples.Retrospective(version) with { Body = $"Account {i}." })];

            // Act
            Retrospective[] winners = await Task.WhenAll(rivals.Select((r, i) => Task.Run(() => Store.ReserveRetrospectiveAsync(r, Samples.Hash($"r{i}"), Ct), Ct)));
            Retrospective later = await Store.ReserveRetrospectiveAsync(Samples.Retrospective(version), Samples.Hash("late"), Ct);
            Retrospective otherVersion = Samples.Retrospective(new VersionRef(thesis, 2));
            Retrospective other = await Store.ReserveRetrospectiveAsync(otherVersion, Samples.Hash("v2"), Ct);

            // Assert
            winners.Select(w => w.Id).Distinct().ShouldHaveSingleItem();
            Retrospective winner = rivals.Single(r => r.Id == winners[0].Id);
            winners.ShouldAllBe(w => w.Body == winner.Body);
            winners[0].ShouldBeEquivalentJson(winner);
            later.Id.ShouldBe(winner.Id);
            other.ShouldBeEquivalentJson(otherVersion);
            (await Store.GetRetrospectiveAsync(winner.Id, Ct)).ShouldBeNull();
            (await Equivalence.ReadAllAsync(t => Store.ListRetrospectivesAsync(thesis, 10, t, Ct))).ShouldBeEmpty();
        }
    }
}
