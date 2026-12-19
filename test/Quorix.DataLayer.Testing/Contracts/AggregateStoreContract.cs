// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The maintained aggregates (<see cref="ITrackRecordStore"/>, <see cref="IDirectionStore"/>,
/// <see cref="ILearningEvidenceStore"/>): idempotent under duplicate delivery, versioned so a stale update never
/// overwrites a newer one, and equal to the aggregate computed from scratch.
/// </summary>
public abstract class AggregateStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly InstrumentRef Ko = InstrumentRef.Create("NYSE", "KO");

    [Fact]
    public async Task GivenAVerdictDeliveredTwice_WhenAppliedToTheAgent_ThenItIsCountedOnce()
    {
        // Arrange
        QxId agent = Samples.NewId();
        ClaimResolution hit = Resolution(Verdict.Supported);
        ClaimResolution miss = Resolution(Verdict.Rejected);
        ClaimResolution unclear = Resolution(Verdict.Inconclusive);

        // Act
        bool first = await Storage.TrackRecords.ApplyToAgentAsync(agent, hit, new Probability(7_200), Ct);
        bool again = await Storage.TrackRecords.ApplyToAgentAsync(agent, hit, new Probability(7_200), Ct);
        await Storage.TrackRecords.ApplyToAgentAsync(agent, miss, new Probability(3_000), Ct);
        await Storage.TrackRecords.ApplyToAgentAsync(agent, unclear, new Probability(5_000), Ct);

        // Assert
        first.ShouldBeTrue();
        again.ShouldBeFalse();
        (await Storage.TrackRecords.GetAgentAsync(agent, Ct)).ShouldBe(ResolutionTally.Empty
            .Add(Verdict.Supported, new Probability(7_200))
            .Add(Verdict.Rejected, new Probability(3_000))
            .Add(Verdict.Inconclusive, new Probability(5_000)));
        (await Storage.TrackRecords.GetAgentAsync(Samples.NewId(), Ct)).ShouldBe(ResolutionTally.Empty);
    }

    [Fact]
    public async Task GivenAClaimAppliedWithOneVerdict_WhenAppliedWithAnother_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        QxId agent = Samples.NewId();
        ClaimResolution hit = Resolution(Verdict.Supported);
        await Storage.TrackRecords.ApplyToAgentAsync(agent, hit, new Probability(7_200), Ct);
        await Storage.TrackRecords.ApplyToInstrumentAsync(Ko, agent, hit, new Probability(7_200), false, 1, Ct);

        // Act
        Func<Task> agentRewrite = () => Storage.TrackRecords.ApplyToAgentAsync(agent, hit with { Verdict = Verdict.Rejected }, new Probability(7_200), Ct);
        Func<Task> instrumentRewrite = () => Storage.TrackRecords.ApplyToInstrumentAsync(Ko, agent, hit, new Probability(6_000), false, 1, Ct);
        Func<Task> pending = () => Storage.TrackRecords.ApplyToAgentAsync(agent, Resolution(Verdict.Pending), Probability.Half, Ct);

        // Assert
        await agentRewrite.ShouldThrowAsync<InvalidOperationException>();
        await instrumentRewrite.ShouldThrowAsync<InvalidOperationException>();
        await pending.ShouldThrowAsync<ArgumentException>();
        (await Storage.TrackRecords.GetAgentAsync(agent, Ct)).Supported.ShouldBe(1);
    }

    [Fact]
    public async Task GivenAgentsShownAndHidden_WhenTheirVerdictsAndDecisionsArrive_ThenTheInstrumentCountsOnlyTheShownUnderTheNewestDecision()
    {
        // Arrange
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "K" + Samples.Unique(4).ToUpperInvariant());
        QxId shown = Samples.NewId();
        QxId banned = Samples.NewId();
        ClaimResolution shownHit = Resolution(Verdict.Supported);
        ClaimResolution bannedHit = Resolution(Verdict.Supported);
        ClaimResolution bannedMiss = Resolution(Verdict.Rejected);

        // Act
        await Storage.TrackRecords.ApplyToInstrumentAsync(instrument, shown, shownHit, new Probability(8_000), false, 4, Ct);
        await Storage.TrackRecords.ApplyToInstrumentAsync(instrument, shown, shownHit, new Probability(8_000), false, 4, Ct);
        await Storage.TrackRecords.ApplyToInstrumentAsync(instrument, banned, bannedHit, new Probability(6_000), true, 6, Ct);

        // A verdict arriving with an older decision keeps the newer one stored: the agent stays hidden.
        await Storage.TrackRecords.ApplyToInstrumentAsync(instrument, banned, bannedMiss, new Probability(6_000), false, 4, Ct);
        ResolutionTally whileBanned = await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct);
        AggregateWrite older = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, banned, false, 5, Ct);
        AggregateWrite conflicting = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, banned, false, 6, Ct);
        AggregateWrite same = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, banned, true, 6, Ct);
        AggregateWrite overturned = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, banned, false, 8, Ct);
        ResolutionTally afterOverturn = await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct);
        AggregateWrite bannedAgain = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, shown, true, 6, Ct);
        ResolutionTally afterBan = await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct);

        // Assert
        ResolutionTally shownTally = ResolutionTally.Empty.Add(Verdict.Supported, new Probability(8_000));
        ResolutionTally bannedTally = ResolutionTally.Empty.Add(Verdict.Supported, new Probability(6_000)).Add(Verdict.Rejected, new Probability(6_000));
        whileBanned.ShouldBe(shownTally);
        older.ShouldBe(AggregateWrite.Stale);
        conflicting.ShouldBe(AggregateWrite.Stale);
        same.ShouldBe(AggregateWrite.Unchanged);
        overturned.ShouldBe(AggregateWrite.Applied);
        afterOverturn.ShouldBe(shownTally.Plus(bannedTally));
        bannedAgain.ShouldBe(AggregateWrite.Applied);
        afterBan.ShouldBe(bannedTally);
    }

    [Fact]
    public async Task GivenAnInclusionDecidedBeforeAnyVerdict_WhenAVerdictArrives_ThenTheStoredDecisionApplies()
    {
        // Arrange
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "K" + Samples.Unique(4).ToUpperInvariant());
        QxId agent = Samples.NewId();
        (await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, agent, true, 6, Ct)).ShouldBe(AggregateWrite.Applied);

        // Act
        await Storage.TrackRecords.ApplyToInstrumentAsync(instrument, agent, Resolution(Verdict.Supported), Probability.Half, false, 2, Ct);

        // Assert
        (await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct)).ShouldBe(ResolutionTally.Empty);
    }

    [Fact]
    public async Task GivenOwnerTheses_WhenDirectionsChange_ThenTheOwnerSummaryFollowsTheContributingTheses()
    {
        // Arrange
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "K" + Samples.Unique(4).ToUpperInvariant());
        QxId owner = Samples.NewId();
        DirectionEntry longBull = Entry(instrument, owner, MarketSide.Bull, Samples.Now.AddDays(90));
        DirectionEntry shortBull = Entry(instrument, owner, MarketSide.Bull, Samples.Now.AddDays(30));
        DirectionEntry bear = Entry(instrument, owner, MarketSide.Bear, Samples.Now.AddDays(60));

        // Act
        await Storage.Directions.ApplyAsync(longBull, Ct);
        await Storage.Directions.ApplyAsync(shortBull, Ct);
        (await Storage.Directions.ApplyAsync(bear, Ct)).ShouldBe(AggregateWrite.Applied);
        (await Storage.Directions.ApplyAsync(bear, Ct)).ShouldBe(AggregateWrite.Unchanged);
        OwnerDirections both = await Storage.Directions.GetOwnerAsync(instrument, owner, Ct);
        await Storage.Directions.ApplyAsync(longBull with { Killed = true }, Ct);
        (await Storage.Directions.ApplyAsync(longBull, Ct)).ShouldBe(AggregateWrite.Unchanged);
        OwnerDirections afterKill = await Storage.Directions.GetOwnerAsync(instrument, owner, Ct);
        await Storage.Directions.ApplyAsync(bear with { Version = 2, Side = MarketSide.None }, Ct);
        await Storage.Directions.ApplyAsync(bear, Ct);
        OwnerDirections afterRevision = await Storage.Directions.GetOwnerAsync(instrument, owner, Ct);

        // Assert
        both.ShouldBe(new OwnerDirections(longBull.ExpiresAt, bear.ExpiresAt));
        both.BothSidesAt(Samples.Now).ShouldBeTrue();
        afterKill.ShouldBe(new OwnerDirections(shortBull.ExpiresAt, bear.ExpiresAt));
        afterRevision.ShouldBe(new OwnerDirections(shortBull.ExpiresAt, null));
        (await Storage.Directions.GetOwnerAsync(instrument, Samples.NewId(), Ct)).ShouldBe(OwnerDirections.None);
    }

    [Fact]
    public async Task GivenAHiddenDecision_WhenAnOlderOrConflictingOneArrives_ThenItIsStaleAndTheNewerOneStands()
    {
        // Arrange
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "K" + Samples.Unique(4).ToUpperInvariant());
        QxId owner = Samples.NewId();
        DirectionEntry bull = Entry(instrument, owner, MarketSide.Bull, Samples.Now.AddDays(90)) with { Generation = 4 };
        await Storage.Directions.ApplyAsync(bull, Ct);

        // Act
        AggregateWrite banned = await Storage.Directions.ApplyAsync(bull with { Hidden = true, Generation = 6 }, Ct);
        AggregateWrite older = await Storage.Directions.ApplyAsync(bull with { Generation = 5 }, Ct);
        AggregateWrite conflicting = await Storage.Directions.ApplyAsync(bull with { Generation = 6 }, Ct);
        OwnerDirections whileBanned = await Storage.Directions.GetOwnerAsync(instrument, owner, Ct);
        AggregateWrite overturned = await Storage.Directions.ApplyAsync(bull with { Generation = 8 }, Ct);

        // Assert
        banned.ShouldBe(AggregateWrite.Applied);
        older.ShouldBe(AggregateWrite.Stale);
        conflicting.ShouldBe(AggregateWrite.Stale);
        whileBanned.ShouldBe(OwnerDirections.None);
        overturned.ShouldBe(AggregateWrite.Applied);
        (await Storage.Directions.GetOwnerAsync(instrument, owner, Ct)).BullUntil.ShouldBe(bull.ExpiresAt);
    }

    [Fact]
    public async Task GivenEvidenceDecisions_WhenAppliedDuplicatedAndChangedByGeneration_ThenTheTallyEqualsTheTallyOfTheDecisionsStored()
    {
        // Arrange: a seeded sequence of links, duplicate deliveries, bans, overturns and stale replays.
        QxId learning = Samples.NewId();
        string context = "C" + Samples.Unique(8).ToUpperInvariant();
        Random random = new(6_517);
        QxId[] owners = [.. Enumerable.Range(0, 3).Select(_ => Samples.NewId())];
        InstrumentRef[] instruments = [Ko, InstrumentRef.Create("NYSE", "PEP")];
        EvidenceDecision[] linked =
        [
            .. Enumerable.Range(0, 8).Select(i => new EvidenceDecision(
                learning,
                context,
                Samples.NewId(),
                i % 3 == 0 ? EdgeType.ContradictedBy : EdgeType.DerivedFrom,
                owners[random.Next(owners.Length)],
                instruments[random.Next(instruments.Length)],
                8_100 + random.Next(3),
                Samples.Now.AddDays(-random.Next(400)),
                Counted: true,
                Generation: 2)),
        ];
        Dictionary<QxId, EvidenceDecision> expected = [];

        // Act
        foreach (EvidenceDecision decision in linked)
        {
            (await Storage.LearningEvidence.ApplyAsync(decision, Ct)).ShouldBe(AggregateWrite.Applied);
            (await Storage.LearningEvidence.ApplyAsync(decision, Ct)).ShouldBe(AggregateWrite.Unchanged);
            expected[decision.RetrospectiveId] = decision;
        }

        for (int step = 0; step < 12; step++)
        {
            EvidenceDecision current = expected[linked[random.Next(linked.Length)].RetrospectiveId];
            EvidenceDecision next = current with { Counted = !current.Counted, Generation = current.Generation + 2 };
            (await Storage.LearningEvidence.ApplyAsync(next, Ct)).ShouldBe(AggregateWrite.Applied);
            (await Storage.LearningEvidence.ApplyAsync(current, Ct)).ShouldBe(AggregateWrite.Stale);
            (await Storage.LearningEvidence.ApplyAsync(next with { Counted = current.Counted }, Ct)).ShouldBe(AggregateWrite.Stale);
            expected[next.RetrospectiveId] = next;
        }

        // Assert
        (await Storage.LearningEvidence.GetTallyAsync(learning, context, Ct)).ShouldBe(LearningEvidenceTally.Of(expected.Values));
        foreach (EdgeType stance in new[] { EdgeType.DerivedFrom, EdgeType.ContradictedBy })
        {
            List<CountedEvidence> listed = [];
            string? token = null;
            do
            {
                Page<CountedEvidence> page = await Storage.LearningEvidence.ListCountedAsync(learning, context, stance, 3, token, Ct);
                listed.AddRange(page.Items);
                token = page.ContinuationToken;
            }
            while (token is not null);
            listed.ShouldBe([.. expected.Values.Where(d => d.Counted && d.Stance == stance).OrderByDescending(d => d.At).ThenBy(d => d.RetrospectiveId.ToString(), StringComparer.Ordinal).Select(d => new CountedEvidence(d.RetrospectiveId, d.At))]);
        }

        (await Storage.LearningEvidence.GetDecisionAsync(learning, linked[0].RetrospectiveId, Ct)).ShouldBe(expected[linked[0].RetrospectiveId]);
        (await Storage.LearningEvidence.GetTallyAsync(learning, "OTHER", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenStoredEvidence_WhenADecisionWithOtherDetailsArrives_ThenItIsInconsistentAndChangesNothing()
    {
        // Arrange
        QxId learning = Samples.NewId();
        EvidenceDecision decision = new(learning, "CTX", Samples.NewId(), EdgeType.DerivedFrom, Samples.NewId(), Ko, 8_105, Samples.Now, true, 2);
        await Storage.LearningEvidence.ApplyAsync(decision, Ct);

        // Act
        AggregateWrite flipped = await Storage.LearningEvidence.ApplyAsync(
            new EvidenceDecision(learning, "CTX", decision.RetrospectiveId, EdgeType.ContradictedBy, decision.OwnerId, Ko, 8_105, Samples.Now, true, 4), Ct);
        AggregateWrite moved = await Storage.LearningEvidence.ApplyAsync(
            new EvidenceDecision(learning, "OTHER", decision.RetrospectiveId, EdgeType.DerivedFrom, decision.OwnerId, Ko, 8_105, Samples.Now, true, 4), Ct);

        // Assert
        flipped.ShouldBe(AggregateWrite.Inconsistent);
        moved.ShouldBe(AggregateWrite.Inconsistent);
        (await Storage.LearningEvidence.GetTallyAsync(learning, "CTX", Ct)).ShouldBe(LearningEvidenceTally.Of([decision]));
    }

    [Fact]
    public async Task GivenOnlyUncountedEvidence_WhenTheTallyIsRead_ThenItIsEmptyNotAbsent()
    {
        // Arrange
        QxId learning = Samples.NewId();

        // Act
        await Storage.LearningEvidence.ApplyAsync(new EvidenceDecision(learning, "CTX", Samples.NewId(), EdgeType.DerivedFrom, Samples.NewId(), Ko, 8_105, Samples.Now, false, 6), Ct);

        // Assert
        (await Storage.LearningEvidence.GetTallyAsync(learning, "CTX", Ct)).ShouldBe(LearningEvidenceTally.Empty);
    }

    private static ClaimResolution Resolution(Verdict verdict) =>
        new(Samples.NewId(), new VersionRef(Samples.NewId(), 1), verdict, Samples.Now, null, null);

    private static DirectionEntry Entry(InstrumentRef instrument, QxId owner, MarketSide side, DateTimeOffset expiresAt) =>
        new(instrument, Samples.NewId(), 1, owner, side, expiresAt, false, false, 2);
}
