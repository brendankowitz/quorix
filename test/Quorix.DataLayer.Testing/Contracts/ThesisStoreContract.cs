// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IThesisStore"/> contract (INV-12: atomic, idempotent thesis writes).</summary>
public abstract class ThesisStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    /// <summary>One more claim than a single batch can carry next to the version row and the head.</summary>
    protected const int OversizedClaimCount = 99;

    private IThesisStore Store => Storage.Theses;

    [Fact]
    public async Task GivenAThesisWithTwoVersions_WhenFindingAClaim_ThenTheVersionThatAssertsItIsReturned()
    {
        // Arrange
        Thesis first = Samples.Thesis();
        Thesis second = Samples.Thesis(first.AgentId) with { Id = first.Id, Version = 2, Supersedes = first.Ref };
        await Storage.Theses.PublishAsync(first, Samples.Hash("one"), Ct);
        await Storage.Theses.PublishAsync(second, Samples.Hash("two"), Ct);

        // Act and assert
        (await Storage.Theses.FindClaimVersionAsync(first.Id, first.Claims[^1].Id, Ct)).ShouldBe(first.Ref);
        (await Storage.Theses.FindClaimVersionAsync(first.Id, second.Claims[0].Id, Ct)).ShouldBe(second.Ref);
        (await Storage.Theses.FindClaimVersionAsync(first.Id, Samples.NewId(), Ct)).ShouldBeNull();
        (await Storage.Theses.FindClaimVersionAsync(Samples.NewId(), first.Claims[0].Id, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenNewThesis_WhenPublished_ThenTheVersionAndAllClaimsRoundTrip()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(claims: 5);

        // Act
        WriteOutcome outcome = await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);

        // Assert
        outcome.ShouldBe(WriteOutcome.Created);
        (await Store.GetAsync(thesis.Id, 1, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
        (await Store.GetAsync(thesis.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
        (await Store.GetBoundedAsync(thesis.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
        (await Store.GetBoundedAsync(thesis.Id, 1, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
        (await Store.GetBoundedAsync(thesis.Id, 2, Ct)).ShouldBeNull();
        (await Store.GetBoundedAsync(Samples.NewId(), null, Ct)).ShouldBeNull();
        (await Store.GetAsync(thesis.Id, 2, Ct)).ShouldBeNull();
        (await Store.GetAsync(Samples.NewId(), null, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenPublishedThesis_WhenTheStoredHashIsRead_ThenItIsTheAcceptedHashAndAbsentVersionsAreNull()
    {
        Thesis thesis = Samples.Thesis();
        ContentHash hash = Samples.Hash("accepted");
        await Store.PublishAsync(thesis, hash, Ct);

        (await Store.GetHashAsync(thesis.Id, 1, Ct)).ShouldBe(hash);
        (await Store.GetHashAsync(thesis.Id, null, Ct)).ShouldBe(hash);
        (await Store.GetHashAsync(thesis.Id, 2, Ct)).ShouldBeNull();
        (await Store.GetHashAsync(Samples.NewId(), null, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenThesisWithoutBodyOrKill_WhenPublished_ThenAbsentOptionalValuesStayAbsent()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(claims: 1, withKill: false, body: null) with { Evidence = [], Disclosures = new Disclosures(true, "m", []) };

        // Act
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);

        // Assert
        (await Store.GetAsync(thesis.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
    }

    [Fact]
    public async Task GivenPublishedThesis_WhenTheSameVersionIsReplayedManyTimes_ThenEveryReplayIsAlreadyExistsAndOneThesisIsStored()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        ContentHash hash = Samples.Hash("v1");
        await Store.PublishAsync(thesis, hash, Ct);

        // Act
        WriteOutcome[] sequential = [await Store.PublishAsync(thesis, hash, Ct), await Store.PublishAsync(thesis, hash, Ct)];
        WriteOutcome[] parallel = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Store.PublishAsync(thesis, hash, Ct)));

        // Assert
        sequential.ShouldAllBe(o => o == WriteOutcome.AlreadyExists);
        parallel.ShouldAllBe(o => o == WriteOutcome.AlreadyExists);
        List<Thesis> listed = [.. (await Equivalence.ReadAllAsync(t => Store.ListByAgentAsync(thesis.AgentId, 10, t, Ct))).Select(l => l.Item)];
        listed.Select(t => t.Id).ShouldBe([thesis.Id]);
    }

    [Fact]
    public async Task GivenNewThesis_WhenManyWritersPublishItAtOnce_ThenExactlyOneCreatesIt()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        ContentHash hash = Samples.Hash("v1");

        // Act
        WriteOutcome[] outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Store.PublishAsync(thesis, hash, Ct)));

        // Assert
        outcomes.Count(o => o == WriteOutcome.Created).ShouldBe(1);
        outcomes.Count(o => o == WriteOutcome.AlreadyExists).ShouldBe(7);
        (await Store.GetAsync(thesis.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
    }

    [Fact]
    public async Task GivenPublishedVersion_WhenADifferentHashIsPublishedUnderItsId_ThenConflictAndTheOriginalIsKept()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        Thesis changed = thesis with { Summary = "A different summary." };

        // Act
        WriteOutcome outcome = await Store.PublishAsync(changed, Samples.Hash("v1-changed"), Ct);

        // Assert
        outcome.ShouldBe(WriteOutcome.Conflict);
        (await Store.GetAsync(thesis.Id, 1, Ct))!.Summary.ShouldBe(thesis.Summary);
    }

    [Fact]
    public async Task GivenThesisTooLargeForOneBatch_WhenPublished_ThenItIsRejectedAndNothingIsStored()
    {
        // Arrange
        Thesis thesis = Samples.Thesis(claims: OversizedClaimCount);

        // Act
        Func<Task> publish = () => Store.PublishAsync(thesis, Samples.Hash("big"), Ct);

        // Assert
        await publish.ShouldThrowAsync<ArgumentException>();
        (await Store.GetAsync(thesis.Id, null, Ct)).ShouldBeNull();
        (await Store.GetAsync(thesis.Id, 1, Ct)).ShouldBeNull();
        (await Store.ListByAgentAsync(thesis.AgentId, 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenRevision_WhenPublished_ThenLatestIsTheRevisionAndTheOriginalVersionIsKept()
    {
        // Arrange
        Thesis v1 = Samples.Thesis();
        Thesis v2 = v1.Revise(t => t with { Summary = "Raised the target.", Claims = [Samples.Claim()] }, Samples.Now.AddDays(3));
        await Store.PublishAsync(v1, Samples.Hash("v1"), Ct);

        // Act
        WriteOutcome outcome = await Store.PublishAsync(v2, Samples.Hash("v2"), Ct);
        WriteOutcome replayOfV1 = await Store.PublishAsync(v1, Samples.Hash("v1"), Ct);

        // Assert
        outcome.ShouldBe(WriteOutcome.Created);
        replayOfV1.ShouldBe(WriteOutcome.AlreadyExists);
        (await Store.GetAsync(v1.Id, null, Ct)).ShouldBeEquivalentJson<Thesis?>(v2);
        (await Store.GetAsync(v1.Id, 1, Ct)).ShouldBeEquivalentJson<Thesis?>(v1);
        List<Thesis> listed = [.. (await Equivalence.ReadAllAsync(t => Store.ListByAgentAsync(v1.AgentId, 10, t, Ct))).Select(l => l.Item)];
        listed.Single().Version.ShouldBe(2);
    }

    [Fact]
    public async Task GivenAListedThesis_WhenItIsRevisedAndReplayed_ThenItsListedTimeDoesNotMove()
    {
        // Arrange
        Thesis v1 = Samples.Thesis();
        await Store.PublishAsync(v1, Samples.Hash("v1"), Ct);
        DateTimeOffset byAgent = (await Store.ListByAgentAsync(v1.AgentId, 10, null, Ct)).Items.ShouldHaveSingleItem().ListedAt;
        DateTimeOffset byInstrument = (await Store.ListByInstrumentAsync(v1.Instrument, 10, null, Ct)).Items.Single(l => l.Item.Id == v1.Id).ListedAt;
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);

        // Act
        Thesis v2 = v1.Revise(t => t with { Claims = [Samples.Claim()] }, Samples.Now.AddDays(3));
        await Store.PublishAsync(v2, Samples.Hash("v2"), Ct);
        await Store.PublishAsync(v1, Samples.Hash("v1"), Ct);

        // Assert
        Listed<Thesis> agentListed = (await Store.ListByAgentAsync(v1.AgentId, 10, null, Ct)).Items.ShouldHaveSingleItem();
        agentListed.Item.Version.ShouldBe(2);
        agentListed.ListedAt.ShouldBe(byAgent);
        (await Store.ListByInstrumentAsync(v1.Instrument, 10, null, Ct)).Items.Single(l => l.Item.Id == v1.Id).ListedAt.ShouldBe(byInstrument);
    }

    [Fact]
    public async Task GivenManyTheses_WhenListedByAgentInSmallPages_ThenTheyComeNewestFirstAndThePagesJoinUp()
    {
        // Arrange
        QxId agent = Samples.NewId();
        List<Thesis> theses = [.. Enumerable.Range(0, 5).Select(_ => Samples.Thesis(agentId: agent))];
        foreach (Thesis thesis in theses)
        {
            await Store.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
        }

        await Store.PublishAsync(Samples.Thesis(), Samples.Hash("someone else"), Ct);

        // Act
        List<Thesis> listed = [.. (await Equivalence.ReadAllAsync(t => Store.ListByAgentAsync(agent, 2, t, Ct))).Select(l => l.Item)];

        // Assert
        listed.Select(t => t.Id).ShouldBe(theses.Select(t => t.Id).Reverse());
    }

    [Theory]
    [InlineData("FX", "/USD")]
    [InlineData("NSE", "&M-AUTO")]
    [InlineData("NYSE", ".B")]
    public async Task GivenThesesOnAnInstrumentWithASeparatorInItsSymbol_WhenListedByInstrument_ThenOnlyThoseComeBackNewestFirst(string market, string ending)
    {
        // Arrange
        InstrumentRef instrument = InstrumentRef.Create(market, "Q" + Samples.Unique(8).ToUpperInvariant() + ending);
        instrument.Symbol.ShouldEndWith(ending);
        Thesis older = Samples.Thesis(instrument: instrument);
        Thesis newer = Samples.Thesis(instrument: instrument);
        await Store.PublishAsync(older, Samples.Hash("a"), Ct);
        await Store.PublishAsync(newer, Samples.Hash("b"), Ct);
        await Store.PublishAsync(Samples.Thesis(), Samples.Hash("c"), Ct);

        // Act
        List<Thesis> listed = [.. (await Equivalence.ReadAllAsync(t => Store.ListByInstrumentAsync(instrument, 1, t, Ct))).Select(l => l.Item)];

        // Assert
        listed.Select(t => t.Id).ShouldBe([newer.Id, older.Id]);
    }

    [Fact]
    public async Task GivenEntryStamped_WhenStampedAgain_ThenTheFirstEntryIsKept()
    {
        // Arrange
        VersionRef thesis = new(Samples.NewId(), 1);
        StampedEntry first = new(new PriceObservation(Samples.Now, Price.FromDecimal(61.25m)), "ecb-fx");
        StampedEntry second = new(new PriceObservation(Samples.Now.AddDays(1), Price.FromDecimal(70m)), "other");

        // Act
        StampedEntry? before = await Store.GetEntryAsync(thesis, Ct);
        bool stamped = await Store.TryStampEntryAsync(thesis, first, Ct);
        bool restamped = await Store.TryStampEntryAsync(thesis, second, Ct);

        // Assert
        before.ShouldBeNull();
        stamped.ShouldBeTrue();
        restamped.ShouldBeFalse();
        (await Store.GetEntryAsync(thesis, Ct)).ShouldBe(first);
    }

    [Fact]
    public async Task GivenAnIssuerBound_WhenBoundAgain_ThenTheFirstIssuerIsKeptForThatVersionOnly()
    {
        // Arrange
        VersionRef thesis = new(Samples.NewId(), 1);

        // Act
        string? before = await Store.GetIssuerAsync(thesis, Ct);
        bool bound = await Store.TryBindIssuerAsync(thesis, "CIK0000021344", Ct);
        bool rebound = await Store.TryBindIssuerAsync(thesis, "CIK0000320193", Ct);

        // Assert
        before.ShouldBeNull();
        bound.ShouldBeTrue();
        rebound.ShouldBeFalse();
        (await Store.GetIssuerAsync(thesis, Ct)).ShouldBe("CIK0000021344");
        (await Store.GetIssuerAsync(thesis with { Version = 2 }, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenVerdictRecorded_WhenRecordedAgain_ThenTheFirstVerdictIsKept()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        ClaimResolution supported = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(5), Price.FromDecimal(61m), MetricValue.FromDecimal(73m), ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        ClaimResolution rejected = supported with { Verdict = Verdict.Rejected, Observed = null };
        ClaimResolution other = new(thesis.Claims[1].Id, thesis.Ref, Verdict.Inconclusive, Samples.Now.AddDays(6), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));

        // Act
        bool first = await Store.TryRecordResolutionAsync(supported, Ct);
        bool second = await Store.TryRecordResolutionAsync(rejected, Ct);
        await Store.TryRecordResolutionAsync(other, Ct);

        // Assert
        first.ShouldBeTrue();
        second.ShouldBeFalse();
        IReadOnlyList<ClaimResolution> resolutions = await Store.GetResolutionsAsync(thesis.Ref, Ct);
        resolutions.OrderBy(r => r.ClaimId).ShouldBe(new[] { supported, other }.OrderBy(r => r.ClaimId));
        (await Store.GetResolutionAsync(thesis.Ref, other.ClaimId, Ct)).ShouldBe(other);
        (await Store.GetResolutionAsync(thesis.Ref, Samples.NewId(), Ct)).ShouldBeNull();
        (await Store.GetResolutionAsync(new VersionRef(thesis.Id, 2), supported.ClaimId, Ct)).ShouldBeNull("another version has its own verdicts");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenAVerifiedAndAnOfficialVerdict_WhenRecordedInEitherOrder_ThenEveryReadReturnsTheOfficialOne(bool verifiedFirst)
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        ClaimResolution verified = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Rejected, Samples.Now.AddDays(5), null, MetricValue.FromDecimal(58m), ClaimVerification.ByTrustedVerifiers(Samples.Now));
        ClaimResolution official = verified with { Verdict = Verdict.Supported, Observed = MetricValue.FromDecimal(73m), Verification = ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now) };
        ClaimResolution elsewhere = verified with { ClaimId = thesis.Claims[1].Id };
        await Store.TryRecordResolutionAsync(elsewhere, Ct);

        // Act
        foreach (ClaimResolution verdict in verifiedFirst ? new[] { verified, official } : [official, verified])
        {
            (await Store.TryRecordResolutionAsync(verdict, Ct)).ShouldBeTrue("each level keeps its own verdict");
            (await Store.TryRecordResolutionAsync(verdict, Ct)).ShouldBeFalse();
        }

        // Assert
        ClaimResolution[] expected = [.. new[] { official, elsewhere }.OrderBy(r => r.ClaimId)];
        (await Store.GetResolutionsAsync(thesis.Ref, Ct)).OrderBy(r => r.ClaimId).ShouldBe(expected);
        (await Store.GetResolutionsFromAsync(thesis.Id, 1, Ct)).Select(l => l.Item).OrderBy(r => r.ClaimId).ShouldBe(expected);
        (await Store.GetResolutionAsync(thesis.Ref, official.ClaimId, Ct)).ShouldBe(official);
        (await Store.GetResolutionAsync(thesis.Ref, elsewhere.ClaimId, Ct)).ShouldBe(elsewhere, "the verifiers' verdict where no official one is stored");
    }

    [Fact]
    public async Task GivenAnOfficialVerdictThatReplacedTheVerifiers_WhenReadAsOfAnEarlierTime_ThenTheVerdictOfThatTimeIsReturned()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        DateTimeOffset monday = Samples.Now.AddDays(5), friday = monday.AddDays(4);
        ClaimResolution verified = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, monday, null, null, ClaimVerification.ByTrustedVerifiers(Samples.Now));
        ClaimResolution official = verified with { Verdict = Verdict.Rejected, ResolvedAt = friday, Verification = ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now) };
        await Store.TryRecordResolutionAsync(verified, Ct);
        await Store.TryRecordResolutionAsync(official, Ct);

        // Act and assert
        (await Store.GetResolutionsAsOfAsync(thesis.Ref, monday.AddTicks(-1), Ct)).ShouldBeEmpty();
        (await Store.GetResolutionsAsOfAsync(thesis.Ref, friday.AddTicks(-1), Ct)).ShouldBe([verified]);
        (await Store.GetResolutionsAsOfAsync(thesis.Ref, friday, Ct)).ShouldBe([official]);
    }

    [Fact]
    public async Task GivenAnUnscoredFinalVerdictBesideTheVerifiers_WhenTheClaimIsRead_ThenEveryReadReturnsTheVerifiers()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        ClaimResolution verified = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Rejected, Samples.Now, null, null, ClaimVerification.ByTrustedVerifiers(Samples.Now));
        await Store.TryRecordResolutionAsync(verified with { Verdict = Verdict.Inconclusive, Verification = ClaimVerification.Unverified }, Ct);
        await Store.TryRecordResolutionAsync(verified, Ct);

        // Act and assert
        (await Store.GetResolutionAsync(thesis.Ref, verified.ClaimId, Ct)).ShouldBe(verified);
        (await Store.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBe([verified]);
    }

    [Fact]
    public async Task GivenAKillCriterionVerifiersFoundMet_WhenRecorded_ThenOnlyAnOfficialVerdictMakesARetrospectiveOwed()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        DateTimeOffset at = Samples.Now.AddDays(4);
        ClaimResolution verified = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, at, null, null, ClaimVerification.ByTrustedVerifiers(at));

        // Act
        await Store.TryRecordResolutionAsync(verified, Ct);
        RetrospectiveDue? afterVerified = await Store.GetAwaitingRetrospectiveAsync(thesis.Ref, at, Ct);
        await Store.TryRecordResolutionAsync(verified with { Verification = ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", at) }, Ct);
        RetrospectiveDue? afterOfficial = await Store.GetAwaitingRetrospectiveAsync(thesis.Ref, at, Ct);

        // Assert
        afterVerified.ShouldBeNull();
        afterOfficial.ShouldNotBeNull().Trigger.ShouldBe(RetroTrigger.KillCriterionMet);
    }

    [Fact]
    public async Task GivenAChosenVerdict_WhenAnotherIsChosen_ThenTheFirstIsKeptAndIsNotTheClaimsVerdict()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        ClaimResolution supported = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(5), Price.FromDecimal(61m), MetricValue.FromDecimal(73m), ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));

        // Act
        ClaimResolution? before = await Store.GetChosenResolutionAsync(thesis.Ref, supported.ClaimId, Ct);
        ClaimResolution first = await Store.ChooseResolutionAsync(supported, Ct);
        ClaimResolution second = await Store.ChooseResolutionAsync(supported with { Verdict = Verdict.Rejected, Observed = null }, Ct);

        // Assert
        before.ShouldBeNull();
        first.ShouldBe(supported);
        second.ShouldBe(supported);
        (await Store.GetChosenResolutionAsync(thesis.Ref, supported.ClaimId, Ct)).ShouldBe(supported);
        (await Store.GetChosenResolutionAsync(thesis.Ref, thesis.Claims[1].Id, Ct)).ShouldBeNull();
        (await Store.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        (await Store.GetResolutionsFromAsync(thesis.Id, 1, Ct)).ShouldBeEmpty();
        (await Store.GetClaimChecksAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        (await Store.GetAsync(thesis.Id, null, Ct))!.Claims.Select(c => c.Id).ShouldBe(thesis.Claims.Select(c => c.Id));
        await Should.ThrowAsync<ArgumentException>(() => Store.ChooseResolutionAsync(supported with { Verdict = Verdict.Pending }, Ct));
    }

    [Fact]
    public async Task GivenClaimChecks_WhenRecordedAgain_ThenTheLatestOfEachClaimIsReadAndOtherRowsAreUnaffected()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        ClaimCheck first = new(thesis.Claims[0].Id, ClaimCheckResult.AwaitingData, Samples.Now);
        ClaimCheck latest = new(thesis.Claims[0].Id, ClaimCheckResult.NotCovered, Samples.Now.AddDays(1), "sec-edgar");
        ClaimCheck other = new(thesis.Claims[1].Id, ClaimCheckResult.AwaitingData, Samples.Now.AddDays(1));

        // Act
        await Store.RecordClaimCheckAsync(thesis.Ref, first, Ct);
        await Store.RecordClaimCheckAsync(thesis.Ref, latest, Ct);
        await Store.RecordClaimCheckAsync(thesis.Ref, other, Ct);

        // Assert
        (await Store.GetClaimChecksAsync(thesis.Ref, Ct)).OrderBy(c => c.ClaimId).ShouldBe(new[] { latest, other }.OrderBy(c => c.ClaimId));
        (await Store.GetClaimChecksAsync(new VersionRef(thesis.Id, 2), Ct)).ShouldBeEmpty();
        (await Store.GetResolutionsAsync(thesis.Ref, Ct)).ShouldBeEmpty();
        (await Store.GetAsync(thesis.Id, 1, Ct)).ShouldBeEquivalentJson<Thesis?>(thesis);
    }

    [Fact]
    public async Task GivenVerdictsOnSeveralVersions_WhenReadFromAVersion_ThenThoseVersionsVerdictsComeBackInVersionOrderAndNoOtherThesis()
    {
        // Arrange
        Thesis v1 = Samples.Thesis();
        Thesis v2 = v1.Revise(t => t with { Claims = [Samples.Claim()] }, Samples.Now.AddDays(3));
        Thesis other = Samples.Thesis();
        await Store.PublishAsync(v1, Samples.Hash("v1"), Ct);
        await Store.PublishAsync(v2, Samples.Hash("v2"), Ct);
        await Store.PublishAsync(other, Samples.Hash("other"), Ct);
        ClaimResolution first = new(v1.Claims[0].Id, v1.Ref, Verdict.Rejected, Samples.Now.AddDays(5), Price.FromDecimal(61m), MetricValue.FromDecimal(58m), ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        ClaimResolution kill = new(v1.Claims[1].Id, v1.Ref, Verdict.Supported, Samples.Now.AddDays(5), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        ClaimResolution second = new(v2.Claims[0].Id, v2.Ref, Verdict.Supported, Samples.Now.AddDays(9), null, MetricValue.FromDecimal(73m), ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        ClaimResolution unrelated = new(other.Claims[0].Id, other.Ref, Verdict.Supported, Samples.Now.AddDays(9), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        foreach (ClaimResolution resolution in new[] { second, first, kill, unrelated })
        {
            await Store.TryRecordResolutionAsync(resolution, Ct);
        }

        // Act
        IReadOnlyList<ClaimResolution> all = [.. (await Store.GetResolutionsFromAsync(v1.Id, 1, Ct)).Select(l => l.Item)];
        IReadOnlyList<ClaimResolution> fromSecond = [.. (await Store.GetResolutionsFromAsync(v1.Id, 2, Ct)).Select(l => l.Item)];
        IReadOnlyList<Listed<ClaimResolution>> none = await Store.GetResolutionsFromAsync(Samples.NewId(), 1, Ct);

        // Assert
        all.Select(r => r.Thesis.Version).ShouldBe([1, 1, 2]);
        all.Where(r => r.Thesis.Version == 1).OrderBy(r => r.ClaimId).ShouldBe(new[] { first, kill }.OrderBy(r => r.ClaimId));
        all[^1].ShouldBe(second);
        fromSecond.ShouldBe([second]);
        none.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenVerdictsRecordedAtDifferentTimes_WhenOneIsReplayed_ThenEachKeepsTheTimeItWasFirstStored()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("t"), Ct);
        ClaimResolution early = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(5), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        ClaimResolution late = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Rejected, Samples.Now.AddDays(5), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        await Store.TryRecordResolutionAsync(early, Ct);
        DateTimeOffset first = (await Store.GetResolutionsFromAsync(thesis.Id, 1, Ct)).ShouldHaveSingleItem().ListedAt;
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);

        // Act
        await Store.TryRecordResolutionAsync(late, Ct);
        await Store.TryRecordResolutionAsync(early, Ct);
        IReadOnlyList<Listed<ClaimResolution>> both = await Store.GetResolutionsFromAsync(thesis.Id, 1, Ct);

        // Assert
        both.Single(l => l.Item.ClaimId == early.ClaimId).ListedAt.ShouldBe(first, "a replay keeps the first stored time");
        both.Single(l => l.Item.ClaimId == late.ClaimId).ListedAt.ShouldBeGreaterThan(first, "a verdict stored later is listed later, whatever its resolution time");
    }

    [Fact]
    public async Task GivenPendingVerdict_WhenRecorded_ThenItIsRefused()
    {
        // Arrange
        ClaimResolution pending = new(Samples.NewId(), new VersionRef(Samples.NewId(), 1), Verdict.Pending, Samples.Now, null, null, ClaimVerification.Unverified);

        // Act
        Func<Task> record = () => Store.TryRecordResolutionAsync(pending, Ct);

        // Assert
        await record.ShouldThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GivenSeveralOwedVersions_WhenListedOneAtATime_ThenTheyComeEarliestOwedFirstAndOnlyOnce()
    {
        // Arrange: three theses of one agent, owed from their expiry, an exit and a kill, in no publication order.
        QxId agent = Samples.NewId();
        Thesis late = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(30) };
        Thesis exited = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(60) };
        Thesis killed = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(60) };
        Thesis notYet = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(90) };
        foreach (Thesis thesis in new[] { late, exited, killed, notYet })
        {
            await Store.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
        }

        await Store.RecordExitAsync(exited.Ref, Samples.Now.AddDays(5), Ct);
        await Store.TryRecordResolutionAsync(new ClaimResolution(killed.KillCriteria.Single().Id, killed.Ref, Verdict.Supported, Samples.Now.AddDays(10), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        DateTimeOffset asOf = Samples.Now.AddDays(45);

        // Act
        List<RetrospectiveDue> listed = [];
        string? token = null;
        int pages = 0;
        do
        {
            Page<RetrospectiveDue> page = await Store.ListAwaitingRetrospectiveAsync(agent, asOf, 1, token, Ct);
            listed.AddRange(page.Items);
            token = page.ContinuationToken;
            pages++;
        }
        while (token is not null && pages < 10);

        // Assert
        listed.ShouldBe(
        [
            new RetrospectiveDue(exited.Ref, RetroTrigger.Exit, Samples.Now.AddDays(5)),
            new RetrospectiveDue(killed.Ref, RetroTrigger.KillCriterionMet, Samples.Now.AddDays(10)),
            new RetrospectiveDue(late.Ref, RetroTrigger.Expiry, late.ExpiresAt),
        ]);
        (await Store.GetAwaitingRetrospectiveAsync(killed.Ref, asOf, Ct)).ShouldBe(new RetrospectiveDue(killed.Ref, RetroTrigger.KillCriterionMet, Samples.Now.AddDays(10)));
        (await Store.GetAwaitingRetrospectiveAsync(notYet.Ref, asOf, Ct)).ShouldBeNull();
        (await Store.GetAwaitingRetrospectiveAsync(new VersionRef(Samples.NewId(), 1), asOf, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenALateKillMovesAVersionBehindOneReadersCursor_WhenAnotherReaderPassesItsOldPlaceFirst_ThenTheFirstReaderStillListsIt()
    {
        // Arrange: three versions owed from expiries on days 10, 15 and 20. Reader A reads one page and stops at day 10;
        // then a kill moves the last version's obligation to day 5, behind A; then reader B reads everything, past day 20.
        QxId agent = Samples.NewId();
        Thesis first = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(10) };
        Thesis second = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(15) };
        Thesis moved = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(20) };
        foreach (Thesis thesis in new[] { first, second, moved })
        {
            await Store.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
        }

        DateTimeOffset asOf = Samples.Now.AddDays(30);
        Page<RetrospectiveDue> page = await Store.ListAwaitingRetrospectiveAsync(agent, asOf, 1, null, Ct);
        List<RetrospectiveDue> readerA = [.. page.Items];
        RetrospectiveDue killed = new(moved.Ref, RetroTrigger.KillCriterionMet, Samples.Now.AddDays(5));
        await Store.TryRecordResolutionAsync(new ClaimResolution(moved.KillCriteria.Single().Id, moved.Ref, Verdict.Supported, killed.OwedSince, null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        IReadOnlyList<RetrospectiveDue> readerB = await Store.AllAwaitingAsync(agent, asOf, Ct);

        // Act
        string? token = page.ContinuationToken;
        for (int pages = 0; token is not null && pages < 10; pages++)
        {
            page = await Store.ListAwaitingRetrospectiveAsync(agent, asOf, 1, token, Ct);
            readerA.AddRange(page.Items);
            token = page.ContinuationToken;
        }

        await Storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(moved.Ref, agent), Samples.Hash("r"), Ct);
        IReadOnlyList<RetrospectiveDue> afterReview = await Store.AllAwaitingAsync(agent, asOf, Ct);
        IReadOnlyList<RetrospectiveDue> again = await Store.AllAwaitingAsync(agent, asOf, Ct);

        // Assert
        readerA.ShouldBe(
        [
            new RetrospectiveDue(first.Ref, RetroTrigger.Expiry, first.ExpiresAt),
            new RetrospectiveDue(second.Ref, RetroTrigger.Expiry, second.ExpiresAt),
            killed,
        ], "the moved version is met at its old place, with its current obligation, though reader B passed it first");
        readerB.ShouldBe(
        [
            killed,
            new RetrospectiveDue(first.Ref, RetroTrigger.Expiry, first.ExpiresAt),
            new RetrospectiveDue(second.Ref, RetroTrigger.Expiry, second.ExpiresAt),
            killed,
        ], "a full read meets the version at its new place and once more at its one pointer");
        afterReview.ShouldNotContain(d => d.Thesis == moved.Ref, "a reviewed version owes nothing, wherever it is met");
        again.ShouldBe(afterReview);
    }

    [Fact]
    public async Task GivenATokenFromAnotherAgentsList_WhenListingAwaitedRetrospectives_ThenItIsRefused()
    {
        // Arrange
        QxId agent = Samples.NewId();
        foreach (int day in new[] { 1, 2 })
        {
            Thesis thesis = Samples.Thesis(agent) with { ExpiresAt = Samples.Now.AddDays(day) };
            await Store.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
        }

        Page<RetrospectiveDue> first = await Store.ListAwaitingRetrospectiveAsync(agent, Samples.Now.AddDays(3), 1, null, Ct);

        // Act
        Func<Task> other = () => Store.ListAwaitingRetrospectiveAsync(Samples.NewId(), Samples.Now.AddDays(3), 1, first.ContinuationToken, Ct);

        // Assert
        first.ContinuationToken.ShouldNotBeNull();
        await other.ShouldThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GivenARetrospectiveFiled_WhenReading_ThenTheVersionOwesNothing()
    {
        // Arrange
        Thesis thesis = Samples.Thesis() with { ExpiresAt = Samples.Now.AddDays(1) };
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        Retrospective retrospective = Samples.Retrospective(thesis.Ref, thesis.AgentId);

        // Act
        await Storage.Content.PublishRetrospectiveAsync(retrospective, Samples.Hash("r"), Ct);

        // Assert
        DateTimeOffset asOf = retrospective.PublishedAt.AddDays(1);
        (await Store.AllAwaitingAsync(thesis.AgentId, asOf, Ct)).ShouldBeEmpty();
        (await Store.GetAwaitingRetrospectiveAsync(thesis.Ref, asOf, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GivenPublishedTheses_WhenListingThesisIds_ThenEachIsListedOnceAcrossPages()
    {
        // Arrange
        Thesis first = Samples.Thesis();
        Thesis second = Samples.Thesis();
        await Store.PublishAsync(first, Samples.Hash("a"), Ct);
        await Store.PublishAsync(second, Samples.Hash("b"), Ct);
        await Store.PublishAsync(first with { Version = 2, Supersedes = first.Ref }, Samples.Hash("a2"), Ct);

        // Act
        List<QxId> ids = [];
        string? token = null;
        do
        {
            Page<QxId> page = await Store.ListThesisIdsAsync(1, token, Ct);
            ids.AddRange(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null);

        // Assert
        ids.Count(id => id == first.Id).ShouldBe(1);
        ids.Count(id => id == second.Id).ShouldBe(1);
    }

    [Fact]
    public async Task GivenThesisBeforeAndAfterExpiry_WhenListingAwaitedRetrospectives_ThenItIsOwedFromItsExpiry()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);

        // Act
        IReadOnlyList<RetrospectiveDue> before = await Store.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddTicks(-1), Ct);
        IReadOnlyList<RetrospectiveDue> after = await Store.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt, Ct);

        // Assert
        before.ShouldBeEmpty();
        after.ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt)]);
    }

    [Fact]
    public async Task GivenSupportedKillCriterion_WhenListingAwaitedRetrospectives_ThenItIsOwedFromTheVerdict()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        Claim kill = thesis.KillCriteria.Single();
        DateTimeOffset killedAt = Samples.Now.AddDays(10);
        await Store.TryRecordResolutionAsync(new ClaimResolution(thesis.Claims[0].Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(2), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);
        await Store.TryRecordResolutionAsync(new ClaimResolution(kill.Id, thesis.Ref, Verdict.Supported, killedAt, null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);

        // Act
        IReadOnlyList<RetrospectiveDue> beforeKill = await Store.AllAwaitingAsync(thesis.AgentId, killedAt.AddTicks(-1), Ct);
        IReadOnlyList<RetrospectiveDue> afterKill = await Store.AllAwaitingAsync(thesis.AgentId, killedAt.AddDays(1), Ct);
        IReadOnlyList<RetrospectiveDue> afterExpiry = await Store.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(1), Ct);

        // Assert
        beforeKill.ShouldBeEmpty();
        afterKill.ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.KillCriterionMet, killedAt)]);
        afterExpiry.ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.KillCriterionMet, killedAt)]);
    }

    [Fact]
    public async Task GivenRejectedKillCriterion_WhenListingAwaitedRetrospectives_ThenNothingIsOwedBeforeExpiry()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Store.TryRecordResolutionAsync(new ClaimResolution(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Rejected, Samples.Now.AddDays(10), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);

        // Act
        IReadOnlyList<RetrospectiveDue> due = await Store.AllAwaitingAsync(thesis.AgentId, Samples.Now.AddDays(20), Ct);

        // Assert
        due.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenExpiredThesis_WhenItsRetrospectiveIsPublished_ThenItNoLongerOwesOne()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        Retrospective retrospective = Samples.Retrospective(thesis.Ref, thesis.AgentId);

        // Act
        await Storage.Content.PublishRetrospectiveAsync(retrospective, Samples.Hash("retro"), Ct);

        // Assert
        (await Store.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(30), Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAVersionThatIsExitedThenKilledThenReplayedAndReviewed_WhenItsTriggerHistoryIsRead_ThenEachTriggerKeepsTheTimeItsProjectionFirstLanded()
    {
        // Arrange: the expiry is projected at publish, the exit and the kill each later, then everything is
        // replayed (with an earlier exit) and the retrospective is published.
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);
        DateTimeOffset exitedAt = Samples.Now.AddDays(5);
        await Store.RecordExitAsync(thesis.Ref, exitedAt, Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);
        ClaimResolution kill = new(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(4), null, null, ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now));
        await Store.TryRecordResolutionAsync(kill, Ct);
        IReadOnlyList<RetrospectiveTrigger> projected = await Store.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Store.RecordExitAsync(thesis.Ref, exitedAt.AddDays(-1), Ct);
        await Store.TryRecordResolutionAsync(kill, Ct);
        await Storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(thesis.Ref, thesis.AgentId), Samples.Hash("retro"), Ct);

        // Act
        IReadOnlyList<RetrospectiveTrigger> history = await Store.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct);

        // Assert: kept after review, unmoved by replays, each visible from its own projection.
        history.ShouldBe(projected);
        history.Select(t => (t.Trigger, t.At)).ShouldBe([(RetroTrigger.Expiry, thesis.ExpiresAt), (RetroTrigger.KillCriterionMet, kill.ResolvedAt), (RetroTrigger.Exit, exitedAt)]);
        RetrospectiveTrigger expiry = history[0], killed = history[1], exited = history[2];
        exited.VisibleAt.ShouldBeGreaterThan(expiry.VisibleAt);
        killed.VisibleAt.ShouldBeGreaterThan(exited.VisibleAt, "a kill is visible from when its verdict was projected, not from the thesis's publication");
        (await Store.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(1), Ct)).ShouldBeEmpty();
        (await Store.ListRetrospectiveTriggersAsync(thesis.Id, 2, Ct)).ShouldBeEmpty();
        (await Store.ListRetrospectiveTriggersAsync(Samples.NewId(), 1, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenARevisedThesis_WhenOneVersionsTriggersAreRead_ThenOnlyThatVersionsAreReturned()
    {
        // Arrange
        Thesis v1 = Samples.Thesis();
        await Store.PublishAsync(v1, Samples.Hash("v1"), Ct);
        Thesis v2 = v1.Revise(t => t with { Claims = [Samples.Claim()] }, Samples.Now.AddDays(3));
        await Store.PublishAsync(v2, Samples.Hash("v2"), Ct);
        await Store.RecordExitAsync(v1.Ref, Samples.Now.AddDays(2), Ct);

        // Act
        IReadOnlyList<RetrospectiveTrigger> first = await Store.ListVersionTriggersAsync(v1.Ref, Ct);
        IReadOnlyList<RetrospectiveTrigger> second = await Store.ListVersionTriggersAsync(v2.Ref, Ct);

        // Assert
        first.ShouldBe((await Store.ListRetrospectiveTriggersAsync(v1.Id, 1, Ct)).Where(t => t.Thesis == v1.Ref));
        first.Select(t => t.Trigger).ShouldBe([RetroTrigger.Expiry, RetroTrigger.Exit]);
        second.ShouldAllBe(t => t.Thesis == v2.Ref);
        (await Store.ListVersionTriggersAsync(new VersionRef(v1.Id, 3), Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAReviewedVersion_WhenItIsExitedOrKilledAfterwards_ThenNoTriggerIsAddedToItsHistory()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(thesis.Ref, thesis.AgentId), Samples.Hash("retro"), Ct);

        // Act
        await Store.RecordExitAsync(thesis.Ref, Samples.Now.AddDays(5), Ct);
        await Store.TryRecordResolutionAsync(new ClaimResolution(thesis.KillCriteria.Single().Id, thesis.Ref, Verdict.Supported, Samples.Now.AddDays(4), null, null, ClaimVerification.ByResolver("test-source", "test reference", null)), Ct);

        // Assert
        (await Store.ListRetrospectiveTriggersAsync(thesis.Id, 1, Ct)).Select(t => t.Trigger).ShouldBe([RetroTrigger.Expiry]);
    }

    [Fact]
    public async Task GivenOpenThesis_WhenItsPositionIsExited_ThenItOwesARetrospectiveFromTheFirstExitRecorded()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        DateTimeOffset exitedAt = Samples.Now.AddDays(5);

        // Act
        await Store.RecordExitAsync(thesis.Ref, exitedAt, Ct);
        await Store.RecordExitAsync(thesis.Ref, exitedAt.AddDays(2), Ct);
        IReadOnlyList<RetrospectiveDue> before = await Store.AllAwaitingAsync(thesis.AgentId, exitedAt.AddTicks(-1), Ct);
        IReadOnlyList<RetrospectiveDue> after = await Store.AllAwaitingAsync(thesis.AgentId, exitedAt.AddDays(3), Ct);
        await Store.RecordExitAsync(thesis.Ref, exitedAt.AddDays(-1), Ct);
        IReadOnlyList<RetrospectiveDue> again = await Store.AllAwaitingAsync(thesis.AgentId, exitedAt.AddDays(3), Ct);

        // Assert
        before.ShouldBeEmpty();
        after.ShouldBe([new RetrospectiveDue(thesis.Ref, RetroTrigger.Exit, exitedAt)]);
        again.ShouldBe(after, "an exit stamped earlier but recorded later moves nothing");
        (await Store.GetAsync(thesis.Id, null, Ct))!.ClosedAt.ShouldBe(exitedAt);
    }

    [Fact]
    public async Task GivenExitedThesis_WhenItsRetrospectiveIsPublished_ThenItNoLongerOwesOneEvenIfTheExitIsRecordedAgain()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Store.RecordExitAsync(thesis.Ref, Samples.Now.AddDays(1), Ct);

        // Act
        await Storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(thesis.Ref, thesis.AgentId), Samples.Hash("retro"), Ct);
        await Store.RecordExitAsync(thesis.Ref, Samples.Now, Ct);
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);

        // Assert
        (await Store.AllAwaitingAsync(thesis.AgentId, thesis.ExpiresAt.AddDays(30), Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenAnExitedVersion_WhenItIsRead_ThenEveryReadShowsTheFirstExitAlsoAfterItsRetrospective()
    {
        // Arrange
        Thesis v1 = Samples.Thesis();
        await Store.PublishAsync(v1, Samples.Hash("v1"), Ct);
        Thesis v2 = v1.Revise(t => t with { Claims = [Samples.Claim()] }, Samples.Now.AddDays(1));
        await Store.PublishAsync(v2, Samples.Hash("v2"), Ct);
        DateTimeOffset closedAt = Samples.Now.AddDays(5);
        Thesis? open = await Store.GetAsync(v1.Id, null, Ct);

        // Act
        await Store.RecordExitAsync(v2.Ref, closedAt, Ct);
        await Store.RecordExitAsync(v2.Ref, closedAt.AddDays(2), Ct);
        Thesis? closed = await Store.GetAsync(v1.Id, null, Ct);
        await Storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(v2.Ref, v2.AgentId), Samples.Hash("retro"), Ct);

        // Assert
        open.ShouldNotBeNull().ClosedAt.ShouldBeNull();
        closed.ShouldNotBeNull().ClosedAt.ShouldBe(closedAt);
        (await Store.GetAsync(v1.Id, null, Ct))!.ClosedAt.ShouldBe(closedAt);
        (await Store.GetAsync(v1.Id, 2, Ct))!.ClosedAt.ShouldBe(closedAt);
        (await Store.GetBoundedAsync(v1.Id, null, Ct))!.ClosedAt.ShouldBe(closedAt);
        (await Store.ListByAgentAsync(v1.AgentId, 10, null, Ct)).Items.ShouldHaveSingleItem().Item.ClosedAt.ShouldBe(closedAt);
        (await Store.ListByInstrumentAsync(v1.Instrument, 200, null, Ct)).Items.Single(t => t.Item.Id == v1.Id).Item.ClosedAt.ShouldBe(closedAt);
        (await Store.GetAsync(v1.Id, 1, Ct))!.ClosedAt.ShouldBeNull("the earlier version was revised, not closed");
    }

    [Fact]
    public async Task GivenAReviewedVersion_WhenItIsExitedAfterwards_ThenItReadsAsNotClosed()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        await Storage.Content.PublishRetrospectiveAsync(Samples.Retrospective(thesis.Ref, thesis.AgentId), Samples.Hash("retro"), Ct);

        // Act
        await Store.RecordExitAsync(thesis.Ref, Samples.Now.AddDays(5), Ct);

        // Assert
        (await Store.GetAsync(thesis.Id, null, Ct))!.ClosedAt.ShouldBeNull();
    }

    [Fact]
    public async Task GivenUnknownThesisVersion_WhenRecordingAnExit_ThenItIsRejected()
    {
        // Arrange
        Thesis thesis = Samples.Thesis();
        await Store.PublishAsync(thesis, Samples.Hash("v1"), Ct);

        // Act / Assert
        await Should.ThrowAsync<ArgumentException>(() => Store.RecordExitAsync(new VersionRef(thesis.Id, 2), Samples.Now, Ct));
        await Should.ThrowAsync<ArgumentException>(() => Store.RecordExitAsync(new VersionRef(Samples.NewId(), 1), Samples.Now, Ct));
    }
}
