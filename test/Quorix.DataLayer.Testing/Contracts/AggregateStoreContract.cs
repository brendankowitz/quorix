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
    public async Task GivenAContributionDeliveredTwice_WhenAppliedToTheAgent_ThenTheReplayIsANoOp()
    {
        // Arrange
        QxId agent = Samples.NewId();
        ClaimResolution hit = Resolution(Verdict.Supported);
        ClaimResolution miss = Resolution(Verdict.Rejected);
        ClaimResolution unclear = Resolution(Verdict.Inconclusive);

        // Act
        bool first = await ApplyAsync(agent, hit, 7_200);
        ResolutionTally afterFirst = await Storage.TrackRecords.GetAgentAsync(agent, Ct);
        bool again = await ApplyAsync(agent, hit, 7_200);
        ResolutionTally afterReplay = await Storage.TrackRecords.GetAgentAsync(agent, Ct);
        await ApplyAsync(agent, miss, 3_000);
        await ApplyAsync(agent, unclear, 5_000);

        // Assert
        first.ShouldBeTrue();
        again.ShouldBeFalse();
        afterReplay.ShouldBe(afterFirst);
        ResolutionTally tally = await Storage.TrackRecords.GetAgentAsync(agent, Ct);
        tally.ShouldBe(ResolutionTally.Of([Full(Verdict.Supported, 7_200), Full(Verdict.Rejected, 3_000), Full(Verdict.Inconclusive, 5_000)]));
        (tally.SupportedWeight, tally.RejectedWeight, tally.InconclusiveWeight).ShouldBe((1_000L, 1_000L, 1_000L));
        (tally.Supported, tally.Decided, tally.Resolved).ShouldBe((1, 2, 3));
        (await Storage.TrackRecords.GetAgentAsync(Samples.NewId(), Ct)).ShouldBe(ResolutionTally.Empty);
        Should.Throw<ArgumentException>(() => new ClaimContribution(Verdict.Pending, Probability.Half, ClaimContribution.FullWeight));
    }

    [Fact]
    public async Task GivenAWeightedContribution_WhenALaterOneOverridesItsVerdictAndWeight_ThenTheTalliesEqualASinglePassOverTheFinalContributions()
    {
        // Arrange: a claim counted as supported at 0.7 weight, then overridden as rejected at full weight and another
        // stated probability, beside a second claim that keeps its contribution.
        QxId agent = Samples.NewId();
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "K" + Samples.Unique(4).ToUpperInvariant());
        ClaimResolution overridden = Resolution(Verdict.Supported);
        ClaimResolution kept = Resolution(Verdict.Supported);
        ClaimContribution verified = new(Verdict.Supported, new Probability(7_200), 700);
        ClaimContribution official = new(Verdict.Rejected, new Probability(6_500), ClaimContribution.FullWeight);
        ClaimContribution other = new(Verdict.Supported, new Probability(8_100), 700);

        // Act
        foreach ((ClaimResolution claim, ClaimContribution contribution) in new[] { (overridden, verified), (kept, other), (overridden, official) })
        {
            await Storage.TrackRecords.ApplyToAgentAsync(agent, claim.Thesis, claim.ClaimId, contribution, Ct);
            await Storage.TrackRecords.ApplyToInstrumentAsync(instrument, agent, claim.Thesis, claim.ClaimId, contribution, false, 1, Ct);
        }

        bool replayed = await Storage.TrackRecords.ApplyToAgentAsync(agent, overridden.Thesis, overridden.ClaimId, official, Ct);

        // Assert
        ResolutionTally expected = ResolutionTally.Of([official, other]);
        (await Storage.TrackRecords.GetAgentAsync(agent, Ct)).ShouldBe(expected);
        (await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct)).ShouldBe(expected);
        (expected.SupportedWeight, expected.RejectedWeight).ShouldBe((700L, 1_000L));
        replayed.ShouldBeFalse();
        (await Storage.TrackRecords.RecountAgentAsync(agent, "pass-1", Ct)).ShouldBe(AggregateWrite.Unchanged);
        (await Storage.TrackRecords.RecountInstrumentAsync(instrument, "pass-1", Ct)).ShouldBe(AggregateWrite.Unchanged);
    }

    [Fact]
    public async Task GivenAnInstrumentWithSeveralAgents_WhenItIsRecountedAFewAgentsAStep_ThenEachStepResumesAfterTheLastAndOnlyTheLastWritesTheTotal()
    {
        // Arrange: three agents' verdicts on one instrument.
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "R" + Samples.Unique(4).ToUpperInvariant());
        QxId[] agents = [.. Enumerable.Range(0, 3).Select(_ => Samples.NewId()).OrderBy(a => a.ToString(), StringComparer.Ordinal)];
        foreach (QxId agent in agents)
        {
            await ApplyOnAsync(instrument, agent, Resolution(Verdict.Supported), 7_000, false, 1);
        }

        ResolutionTally total = await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct);

        // Act
        RecountStep first = await Storage.TrackRecords.RecountInstrumentAsync(instrument, "pass-1", null, 2, Ct);
        RecountStep second = await Storage.TrackRecords.RecountInstrumentAsync(instrument, "pass-1", first.Next, 2, Ct);
        RecountStep again = await Storage.TrackRecords.RecountInstrumentAsync(instrument, "pass-1", null, 2, Ct);
        RecountStep nextPass = await Storage.TrackRecords.RecountInstrumentAsync(instrument, "pass-2", null, 5, Ct);

        // Assert
        first.ShouldBe(new RecountStep(AggregateWrite.Unchanged, agents[1].ToString()));
        second.ShouldBe(RecountStep.Done, "the last agent is recounted and the total written in the same step");
        again.ShouldBe(RecountStep.Done, "a pass already recorded on the total is not recounted again");
        nextPass.ShouldBe(RecountStep.Done);
        (await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct)).ShouldBe(total);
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
        await ApplyOnAsync(instrument, shown, shownHit, 8_000, false, 4);
        await ApplyOnAsync(instrument, shown, shownHit, 8_000, false, 4);
        await ApplyOnAsync(instrument, banned, bannedHit, 6_000, true, 6);

        // A verdict arriving with an older decision keeps the newer one stored: the agent stays hidden.
        await ApplyOnAsync(instrument, banned, bannedMiss, 6_000, false, 4);
        ResolutionTally whileBanned = await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct);
        AggregateWrite older = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, banned, false, 5, Ct);
        AggregateWrite conflicting = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, banned, false, 6, Ct);
        AggregateWrite same = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, banned, true, 6, Ct);
        AggregateWrite overturned = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, banned, false, 8, Ct);
        ResolutionTally afterOverturn = await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct);
        AggregateWrite bannedAgain = await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, shown, true, 6, Ct);
        ResolutionTally afterBan = await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct);
        AggregateWrite recounted = await Storage.TrackRecords.RecountInstrumentAsync(instrument, "pass-1", Ct);

        // Assert
        ResolutionTally shownTally = ResolutionTally.Of([Full(Verdict.Supported, 8_000)]);
        ResolutionTally bannedTally = ResolutionTally.Of([Full(Verdict.Supported, 6_000), Full(Verdict.Rejected, 6_000)]);
        whileBanned.ShouldBe(shownTally);
        older.ShouldBe(AggregateWrite.Stale);
        conflicting.ShouldBe(AggregateWrite.Stale);
        same.ShouldBe(AggregateWrite.Unchanged);
        overturned.ShouldBe(AggregateWrite.Applied);
        afterOverturn.ShouldBe(shownTally.Plus(bannedTally));
        bannedAgain.ShouldBe(AggregateWrite.Applied);
        afterBan.ShouldBe(bannedTally);
        recounted.ShouldBe(AggregateWrite.Unchanged);
    }

    [Fact]
    public async Task GivenContributionsAndBansInterleaved_WhenTheyRaceOnOneInstrument_ThenEveryOneLandsAndTheTotalFollowsTheLastDecision()
    {
        // Arrange: one writer applies an agent's verdicts while another bans and restores the agent, so the agent's row
        // and the instrument's total change between an apply's separate reads of them.
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "Z" + Samples.Unique(4).ToUpperInvariant());
        QxId agent = Samples.NewId();
        QxId other = Samples.NewId();
        ClaimResolution steady = Resolution(Verdict.Rejected);
        await ApplyOnAsync(instrument, other, steady, 4_000, false, 1);
        ClaimResolution[] verdicts = [.. Enumerable.Range(0, 10).Select(_ => Resolution(Verdict.Supported))];

        // Act
        Task applies = Task.Run(async () =>
        {
            foreach (ClaimResolution verdict in verdicts)
            {
                await ApplyOnAsync(instrument, agent, verdict, 7_000, false, 1);
            }
        });
        Task bans = Task.Run(async () =>
        {
            for (long generation = 2; generation <= 11; generation++)
            {
                await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, agent, hidden: generation % 2 == 0, generation, Ct);
            }
        });
        await Task.WhenAll(applies, bans);

        // Assert: generation 11 restored the agent, so every verdict of both agents counts, once.
        ResolutionTally expected = ResolutionTally.Of([Full(Verdict.Rejected, 4_000), .. verdicts.Select(_ => Full(Verdict.Supported, 7_000))]);
        (await Storage.TrackRecords.GetInstrumentAsync(instrument, Ct)).ShouldBe(expected);
        (await Storage.TrackRecords.RecountInstrumentAsync(instrument, "pass-1", Ct)).ShouldBe(AggregateWrite.Unchanged);
    }

    [Fact]
    public async Task GivenAnInclusionDecidedBeforeAnyVerdict_WhenAVerdictArrives_ThenTheStoredDecisionApplies()
    {
        // Arrange
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "K" + Samples.Unique(4).ToUpperInvariant());
        QxId agent = Samples.NewId();
        (await Storage.TrackRecords.SetInstrumentInclusionAsync(instrument, agent, true, 6, Ct)).ShouldBe(AggregateWrite.Applied);

        // Act
        await ApplyOnAsync(instrument, agent, Resolution(Verdict.Supported), 5_000, false, 2);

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
        OwnerDirections both = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        await Storage.Directions.ApplyAsync(longBull with { Killed = true }, Ct);
        (await Storage.Directions.ApplyAsync(longBull, Ct)).ShouldBe(AggregateWrite.Unchanged);
        OwnerDirections afterKill = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        await Storage.Directions.ApplyAsync(bear with { Version = 2, Side = MarketSide.None }, Ct);
        await Storage.Directions.ApplyAsync(bear, Ct);
        OwnerDirections afterRevision = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);

        // Assert
        both.ShouldBe(new OwnerDirections(longBull.ExpiresAt, bear.ExpiresAt));
        both.BothSidesAt(Samples.Now).ShouldBeTrue();
        afterKill.ShouldBe(new OwnerDirections(shortBull.ExpiresAt, bear.ExpiresAt));
        afterRevision.ShouldBe(new OwnerDirections(shortBull.ExpiresAt, null));
        (await Storage.Directions.GetOwnerAsync(instrument, Samples.NewId(), Samples.Now, Ct)).ShouldBe(OwnerDirections.None);
    }

    [Fact]
    public async Task GivenACommittedBullVersion_WhenABearRevisionIsAnnouncedAndThenReconciledAsBull_ThenTheSummaryShowsOnlyBull()
    {
        // Arrange: version 4 is committed bullish; version 5 is announced bearish before its home write.
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "P" + Samples.Unique(4).ToUpperInvariant());
        QxId owner = Samples.NewId();
        DirectionEntry v4 = Entry(instrument, owner, MarketSide.Bull, Samples.Now.AddDays(90)) with { Version = 4 };
        await Storage.Directions.ApplyAsync(v4, Ct);
        DirectionEntry announced = v4 with { Version = 5, Side = MarketSide.Bear, ExpiresAt = Samples.Now.AddDays(80), Provisional = true, LapsesAt = Samples.Now.AddMinutes(30) };

        // Act
        await Storage.Directions.ApplyAsync(announced, Ct);
        OwnerDirections whilePending = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        await Storage.Directions.ApplyAsync(v4 with { Version = 5 }, Ct);
        OwnerDirections reconciled = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        AggregateWrite lateAnnouncement = await Storage.Directions.ApplyAsync(announced, Ct);

        // Assert: the announcement adds a side beside the committed one, and the stored version replaces it.
        whilePending.ShouldBe(new OwnerDirections(v4.ExpiresAt, announced.ExpiresAt));
        reconciled.ShouldBe(new OwnerDirections(v4.ExpiresAt, null));
        lateAnnouncement.ShouldBe(AggregateWrite.Unchanged, "an announcement of a version already reconciled changes nothing");
        (await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct)).ShouldBe(reconciled);
    }

    [Fact]
    public async Task GivenCompetingRevisionsAnnouncingDifferentSidesForOneVersion_WhenOneIsStored_ThenBothSidesCountUntilTheStoredVersionReconciles()
    {
        // Arrange: an unlisted HOLD at version 1; two requests revise it to version 2, one BUY and one SELL, and each
        // announces its side before its home write. The BUY is announced again by a retry, later.
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "C" + Samples.Unique(4).ToUpperInvariant());
        QxId owner = Samples.NewId();
        DirectionEntry hold = Entry(instrument, owner, MarketSide.None, Samples.Now.AddDays(90));
        await Storage.Directions.ApplyAsync(hold, Ct);
        DirectionEntry buy = hold with { Version = 2, Side = MarketSide.Bull, ExpiresAt = Samples.Now.AddDays(70), Provisional = true, LapsesAt = Samples.Now.AddMinutes(30) };
        DirectionEntry sell = buy with { Side = MarketSide.Bear, ExpiresAt = Samples.Now.AddDays(50) };
        DirectionEntry retried = buy with { ExpiresAt = Samples.Now.AddDays(75), LapsesAt = Samples.Now.AddMinutes(45) };

        // Act
        await Storage.Directions.ApplyAsync(buy, Ct);
        await Storage.Directions.ApplyAsync(sell, Ct);
        OwnerDirections both = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        AggregateWrite renewed = await Storage.Directions.ApplyAsync(retried, Ct);
        await Storage.Directions.ApplyAsync(hold, Ct);
        OwnerDirections afterOlderReconcile = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        await Storage.Directions.ApplyAsync(hold with { Version = 2, Side = MarketSide.Bear, ExpiresAt = Samples.Now.AddDays(60) }, Ct);
        OwnerDirections stored = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);

        // Assert: neither announcement replaces the other; only the stored version's reconcile clears them.
        both.ShouldBe(new OwnerDirections(buy.ExpiresAt, sell.ExpiresAt));
        renewed.ShouldBe(AggregateWrite.Applied, "a retried announcement renews its lapse");
        afterOlderReconcile.ShouldBe(new OwnerDirections(retried.ExpiresAt, sell.ExpiresAt));
        stored.ShouldBe(new OwnerDirections(null, Samples.Now.AddDays(60)));
    }

    [Fact]
    public async Task GivenAnAnnouncementForANewThesis_WhenItIsAbandonedOrReconciled_ThenItOnlyEverAddsASideUntilItLapsesOrIsReplaced()
    {
        // Arrange: two new theses announced; neither home version is ever stored.
        InstrumentRef instrument = InstrumentRef.Create("NYSE", "Q" + Samples.Unique(4).ToUpperInvariant());
        QxId owner = Samples.NewId();
        DateTimeOffset lapse = Samples.Now.AddMinutes(30);
        DirectionEntry abandoned = Entry(instrument, owner, MarketSide.Bear, Samples.Now.AddDays(40)) with { Provisional = true, LapsesAt = lapse };
        DirectionEntry published = Entry(instrument, owner, MarketSide.Bull, Samples.Now.AddDays(20)) with { Provisional = true, LapsesAt = lapse };
        DirectionEntry stale = published with { Version = 0, Provisional = false, Side = MarketSide.Bear };

        // Act
        await Storage.Directions.ApplyAsync(abandoned, Ct);
        await Storage.Directions.ApplyAsync(published, Ct);
        OwnerDirections announced = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        OwnerDirections lapsed = await Storage.Directions.GetOwnerAsync(instrument, owner, lapse, Ct);
        await Storage.Directions.ApplyAsync(stale, Ct);
        OwnerDirections afterOlder = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        await Storage.Directions.ApplyAsync(published with { Provisional = false, ExpiresAt = Samples.Now.AddDays(60) }, Ct);
        OwnerDirections committed = await Storage.Directions.GetOwnerAsync(instrument, owner, lapse, Ct);

        // Assert: an announcement counts until its thesis expires while it has not lapsed, not at all once it has
        // lapsed with its home version absent; an older reconcile keeps it, the version's reconcile replaces it.
        announced.ShouldBe(new OwnerDirections(published.ExpiresAt, abandoned.ExpiresAt));
        lapsed.ShouldBe(OwnerDirections.None, "an announcement whose home version never landed stops counting once it lapses");
        afterOlder.ShouldBe(announced);
        committed.ShouldBe(new OwnerDirections(Samples.Now.AddDays(60), null));
    }

    [Fact]
    public async Task GivenALapsedAnnouncement_WhenItsHomeVersionIsStored_ThenItCountsUntilTheThesisExpires()
    {
        // Arrange: version 1 committed bullish; version 2 announced bearish and stored at home, but its projection (and
        // the hold that follows a stored write) never ran. A second thesis's announcement was abandoned behind it.
        Thesis stored = Samples.Thesis();
        Thesis v2 = stored with { Version = 2 };
        await Storage.Theses.PublishAsync(v2, Samples.Hash(v2.Id + ":2"), Ct);
        QxId owner = Samples.NewId();
        DateTimeOffset lapse = Samples.Now.AddMinutes(30);
        DirectionEntry v1 = new(stored.Instrument, stored.Id, 1, owner, MarketSide.Bull, Samples.Now.AddDays(90), false, false, 2);
        await Storage.Directions.ApplyAsync(v1, Ct);
        await Storage.Directions.ApplyAsync(v1 with { Version = 2, Side = MarketSide.Bear, ExpiresAt = Samples.Now.AddDays(70), Provisional = true, LapsesAt = lapse }, Ct);
        DirectionEntry other = Entry(stored.Instrument, owner, MarketSide.Bear, Samples.Now.AddDays(80)) with { Provisional = true, LapsesAt = lapse };
        await Storage.Directions.ApplyAsync(other, Ct);

        // Act
        OwnerDirections afterLapse = await Storage.Directions.GetOwnerAsync(stored.Instrument, owner, lapse.AddDays(1), Ct);

        // Assert: the abandoned announcement (latest expiry, home absent) is passed over; the stored one still counts.
        afterLapse.ShouldBe(new OwnerDirections(v1.ExpiresAt, Samples.Now.AddDays(70)));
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
        OwnerDirections whileBanned = await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct);
        AggregateWrite overturned = await Storage.Directions.ApplyAsync(bull with { Generation = 8 }, Ct);

        // Assert
        banned.ShouldBe(AggregateWrite.Applied);
        older.ShouldBe(AggregateWrite.Stale);
        conflicting.ShouldBe(AggregateWrite.Stale);
        whileBanned.ShouldBe(OwnerDirections.None);
        overturned.ShouldBe(AggregateWrite.Applied);
        (await Storage.Directions.GetOwnerAsync(instrument, owner, Samples.Now, Ct)).BullUntil.ShouldBe(bull.ExpiresAt);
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
        (await Storage.LearningEvidence.GetTallyAsync(learning, context, DateTimeOffset.MaxValue, Ct)).ShouldBe(LearningEvidenceTally.Of(expected.Values));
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
        (await Storage.LearningEvidence.GetTallyAsync(learning, "OTHER", DateTimeOffset.MaxValue, Ct)).ShouldBeNull();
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
        (await Storage.LearningEvidence.GetTallyAsync(learning, "CTX", DateTimeOffset.MaxValue, Ct)).ShouldBe(LearningEvidenceTally.Of([decision]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenSupportAroundALeapDayAndManyOlderSupports_WhenOneStopsCounting_ThenTheLapseIsTheLatestOfTheRest(bool removeTheLeapDay)
    {
        // Arrange: 29 February 2024 06:00 lapses on 28 February 2026 06:00 (the clamp), before 28 February 2024 12:00,
        // which lapses that day at 12:00; forty older supports lapse earlier still.
        QxId learning = Samples.NewId();
        string context = "C" + Samples.Unique(8).ToUpperInvariant();
        EvidenceDecision Support(DateTimeOffset at) => new(learning, context, Samples.NewId(), EdgeType.DerivedFrom, Samples.NewId(), Ko, 8_100, at, Counted: true, Generation: 1);
        EvidenceDecision leap = Support(new DateTimeOffset(2024, 2, 29, 6, 0, 0, TimeSpan.Zero));
        EvidenceDecision eve = Support(new DateTimeOffset(2024, 2, 28, 12, 0, 0, TimeSpan.Zero));
        EvidenceDecision[] older = [.. Enumerable.Range(7, 40).Select(i => Support(eve.At.AddHours(-i)))];
        foreach (EvidenceDecision decision in (EvidenceDecision[])[.. older, eve, leap])
        {
            await Storage.LearningEvidence.ApplyAsync(decision, Ct);
        }

        LearningEvidenceTally? before = await Storage.LearningEvidence.GetTallyAsync(learning, context, DateTimeOffset.MaxValue, Ct);
        EvidenceDecision removed = removeTheLeapDay ? leap : eve;

        // Act
        (await Storage.LearningEvidence.ApplyAsync(removed with { Counted = false, Generation = 2 }, Ct)).ShouldBe(AggregateWrite.Applied);
        LearningEvidenceTally? after = await Storage.LearningEvidence.GetTallyAsync(learning, context, DateTimeOffset.MaxValue, Ct);
        LearningEvidenceTally? asOfBeforeLeap = await Storage.LearningEvidence.GetTallyAsync(learning, context, eve.At.AddHours(-1), Ct);

        // Assert
        before.ShouldNotBeNull().SupportLapsesAt.ShouldBe(new DateTimeOffset(2026, 2, 28, 12, 0, 0, TimeSpan.Zero));
        after.ShouldNotBeNull().SupportLapsesAt.ShouldBe(removeTheLeapDay
            ? new DateTimeOffset(2026, 2, 28, 12, 0, 0, TimeSpan.Zero)
            : new DateTimeOffset(2026, 2, 28, 6, 0, 0, TimeSpan.Zero));
        asOfBeforeLeap.ShouldNotBeNull().SupportLapsesAt.ShouldBe(LearningEvidenceTally.LapseOf(older[0].At), "support dated after the read is left out");
    }

    [Fact]
    public async Task GivenALearningMark_WhenDoubtedAndVerifiedAcrossEpochs_ThenItCarriesTheEpochOfTheLastVerificationAndKeepsARecentDoubt()
    {
        // Arrange
        QxId learning = Samples.NewId();
        LearningMark? none = await Storage.LearningEvidence.GetMarkAsync(learning, Ct);

        // Act
        bool first = await Storage.LearningEvidence.MarkConsistentAsync(learning, DateTimeOffset.MinValue, 3, Ct);
        LearningMark? marked = await Storage.LearningEvidence.GetMarkAsync(learning, Ct);
        bool later = await Storage.LearningEvidence.MarkConsistentAsync(learning, DateTimeOffset.MinValue, 4, Ct);
        LearningMark? moved = await Storage.LearningEvidence.GetMarkAsync(learning, Ct);
        await Storage.LearningEvidence.MarkInconsistentAsync(learning, Samples.Now, Ct);
        bool refused = await Storage.LearningEvidence.MarkConsistentAsync(learning, Samples.Now, 5, Ct);
        LearningMark? doubted = await Storage.LearningEvidence.GetMarkAsync(learning, Ct);
        bool cleared = await Storage.LearningEvidence.MarkConsistentAsync(learning, Samples.Now.AddSeconds(1), 5, Ct);
        bool downgraded = await Storage.LearningEvidence.MarkConsistentAsync(learning, DateTimeOffset.MinValue, 4, Ct);

        // Assert
        none.ShouldBeNull("nothing vouches for a learning never marked");
        first.ShouldBeTrue();
        marked.ShouldBe(new LearningMark(true, 3));
        later.ShouldBeTrue();
        moved.ShouldBe(new LearningMark(true, 4), "a verification in a later epoch replaces the earlier epoch's mark");
        refused.ShouldBeFalse("a doubt raised at or after the verification began is kept");
        doubted.ShouldNotBeNull().Consistent.ShouldBeFalse();
        cleared.ShouldBeTrue();
        downgraded.ShouldBeFalse("a delayed write from an earlier epoch never replaces a later epoch's mark");
        (await Storage.LearningEvidence.GetMarkAsync(learning, Ct)).ShouldBe(new LearningMark(true, 5));
    }

    [Fact]
    public async Task GivenOnlyUncountedEvidence_WhenTheTallyIsRead_ThenItIsEmptyNotAbsent()
    {
        // Arrange
        QxId learning = Samples.NewId();

        // Act
        await Storage.LearningEvidence.ApplyAsync(new EvidenceDecision(learning, "CTX", Samples.NewId(), EdgeType.DerivedFrom, Samples.NewId(), Ko, 8_105, Samples.Now, false, 6), Ct);

        // Assert
        (await Storage.LearningEvidence.GetTallyAsync(learning, "CTX", DateTimeOffset.MaxValue, Ct)).ShouldBe(LearningEvidenceTally.Empty);
    }

    private static ClaimContribution Full(Verdict verdict, int bps) => ClaimContribution.Full(verdict, new Probability(bps));

    private Task<bool> ApplyAsync(QxId agent, ClaimResolution resolution, int bps) =>
        Storage.TrackRecords.ApplyToAgentAsync(agent, resolution.Thesis, resolution.ClaimId, Full(resolution.Verdict, bps), Ct);

    private Task<bool> ApplyOnAsync(InstrumentRef instrument, QxId agent, ClaimResolution resolution, int bps, bool hidden, long generation) =>
        Storage.TrackRecords.ApplyToInstrumentAsync(instrument, agent, resolution.Thesis, resolution.ClaimId, Full(resolution.Verdict, bps), hidden, generation, Ct);

    private static ClaimResolution Resolution(Verdict verdict) =>
        new(Samples.NewId(), new VersionRef(Samples.NewId(), 1), verdict, Samples.Now, null, null);

    private static DirectionEntry Entry(InstrumentRef instrument, QxId owner, MarketSide side, DateTimeOffset expiresAt) =>
        new(instrument, Samples.NewId(), 1, owner, side, expiresAt, false, false, 2);
}
