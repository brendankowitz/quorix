// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// The <see cref="IFeedbackStore"/> contract: per submitter, a repeat of the same kind and summary in the window
/// returns the stored report, the limit holds (also under concurrent submissions), and reports round-trip whole.
/// </summary>
public abstract class FeedbackStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private IFeedbackStore Store => Storage.Feedback;

    [Fact]
    public async Task GivenAFullReport_WhenItIsSubmittedAndRepeatedWithOtherCaseAndSpacing_ThenTheRepeatReturnsTheStoredReportWhole()
    {
        // Arrange
        FeedbackSubmitter agent = Agent();
        FeedbackReport report = Report(agent, "qx_publish_thesis answers 500", Samples.Now) with
        {
            Context = new FeedbackContext("qx_publish_thesis", "4bf92f3577b34da6a3ce929d0e0e4736", "server_error", 500, Samples.Now.AddMinutes(-3), ["Publish a thesis.", "Read the answer."]),
        };
        FeedbackReport repeat = Report(agent, "  QX_PUBLISH_THESIS answers 500 ", Samples.Now.AddHours(2)) with { Details = "Again." };

        // Act
        FeedbackSubmission first = await Store.SubmitAsync(report, 10, Day, Ct);
        FeedbackSubmission second = await Store.SubmitAsync(repeat, 10, Day, Ct);

        // Assert
        first.ShouldBe(new FeedbackSubmission.Accepted(report));
        FeedbackReport existing = second.ShouldBeOfType<FeedbackSubmission.Duplicate>().Existing;
        existing.ShouldBe(report, "the stored report round-trips, context, steps and submitter included");
        existing.Status.ShouldBe(FeedbackStatus.New);
        existing.IssueNumber.ShouldBeNull();
        existing.IssueUrl.ShouldBeNull();
    }

    [Fact]
    public async Task GivenAnAnonymousReportWithoutContext_WhenItIsRepeated_ThenTheAbsentFieldsStayAbsent()
    {
        // Arrange
        FeedbackSubmitter anonymous = Anonymous();
        FeedbackReport report = Report(anonymous, "Registration answers 500", Samples.Now, FeedbackKind.Question);

        // Act
        await Store.SubmitAsync(report, 3, Day, Ct);
        FeedbackSubmission repeat = await Store.SubmitAsync(Report(anonymous, "Registration answers 500", Samples.Now.AddMinutes(1), FeedbackKind.Question), 3, Day, Ct);

        // Assert
        FeedbackReport existing = repeat.ShouldBeOfType<FeedbackSubmission.Duplicate>().Existing;
        existing.ShouldBe(report);
        existing.Submitter.IsAnonymous.ShouldBeTrue();
        existing.Submitter.Handle.ShouldBeNull();
        existing.Context.ShouldBe(FeedbackContext.None);
    }

    [Fact]
    public async Task GivenTheSameSummary_WhenSentAsAnotherKindByAnotherSubmitterOrAfterTheWindow_ThenEachIsANewReport()
    {
        // Arrange
        FeedbackSubmitter agent = Agent();
        FeedbackReport bug = Report(agent, "Digest skips items", Samples.Now);

        // Act
        await Store.SubmitAsync(bug, 10, Day, Ct);
        FeedbackSubmission feature = await Store.SubmitAsync(Report(agent, "Digest skips items", Samples.Now, FeedbackKind.Feature), 10, Day, Ct);
        FeedbackSubmission other = await Store.SubmitAsync(Report(Agent(), "Digest skips items", Samples.Now), 10, Day, Ct);
        FeedbackSubmission later = await Store.SubmitAsync(Report(agent, "Digest skips items", Samples.Now + Day), 10, Day, Ct);

        // Assert
        feature.ShouldBeOfType<FeedbackSubmission.Accepted>();
        other.ShouldBeOfType<FeedbackSubmission.Accepted>("duplicates are counted per submitter");
        later.ShouldBeOfType<FeedbackSubmission.Accepted>("a report received a whole window later is not a repeat");
    }

    [Fact]
    public async Task GivenASubmitterAtItsLimit_WhenAnotherReportArrives_ThenItIsRefusedUntilTheOldestLeavesTheWindow()
    {
        // Arrange
        FeedbackSubmitter network = Anonymous();
        for (int i = 0; i < 3; i++)
        {
            (await Store.SubmitAsync(Report(network, $"Report {i}", Samples.Now.AddHours(i)), 3, Day, Ct)).ShouldBeOfType<FeedbackSubmission.Accepted>();
        }

        // Act
        FeedbackSubmission full = await Store.SubmitAsync(Report(network, "Report 3", Samples.Now.AddHours(5)), 3, Day, Ct);
        FeedbackSubmission repeat = await Store.SubmitAsync(Report(network, "Report 1", Samples.Now.AddHours(5)), 3, Day, Ct);
        FeedbackSubmission afterOldest = await Store.SubmitAsync(Report(network, "Report 3", Samples.Now + Day), 3, Day, Ct);
        FeedbackSubmission otherNetwork = await Store.SubmitAsync(Report(Anonymous(), "Report 3", Samples.Now.AddHours(5)), 3, Day, Ct);

        // Assert
        full.ShouldBe(new FeedbackSubmission.LimitReached(Samples.Now + Day));
        repeat.ShouldBeOfType<FeedbackSubmission.Duplicate>("a repeat is answered even at the limit, and does not count");
        afterOldest.ShouldBeOfType<FeedbackSubmission.Accepted>("the oldest report has left the window");
        otherNetwork.ShouldBeOfType<FeedbackSubmission.Accepted>("limits are per submitter");
    }

    [Fact]
    public async Task GivenAStoredReport_WhenTheSameReportIsSubmittedAgain_ThenItIsADuplicateOfItselfEvenAfterTheWindow()
    {
        // Arrange
        FeedbackSubmitter agent = Agent();
        FeedbackReport report = Report(agent, "Replay me", Samples.Now);
        await Store.SubmitAsync(report, 10, Day, Ct);
        await Store.SubmitAsync(Report(agent, "Newer report", Samples.Now + Day + Day), 10, Day, Ct);

        // Act
        FeedbackSubmission replay = await Store.SubmitAsync(report, 10, Day, Ct);

        // Assert
        replay.ShouldBe(new FeedbackSubmission.Duplicate(report));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAReportThatLeftTheLedger_WhenItIsReplayedWithTheLimitReachedOrANewerSameSummaryStored_ThenItStillAnswersItself(bool sameSummary)
    {
        // Arrange: a later report pushes the first out of the window (and the ledger); the submitter is then full.
        FeedbackSubmitter agent = Agent();
        FeedbackReport report = Report(agent, "Replay me", Samples.Now);
        await Store.SubmitAsync(report, 1, Day, Ct);
        FeedbackReport newer = Report(agent, sameSummary ? "Replay me" : "Newer report", Samples.Now + Day + Day);
        (await Store.SubmitAsync(newer, 1, Day, Ct)).ShouldBeOfType<FeedbackSubmission.Accepted>();

        // Act
        FeedbackSubmission replay = await Store.SubmitAsync(report, 1, Day, Ct);

        // Assert
        replay.ShouldBe(new FeedbackSubmission.Duplicate(report), "a replay is checked before duplicates and the limit");
    }

    [Fact]
    public async Task GivenUnclaimedAgentsAndAnonymousCallersOnOneNetwork_WhenTheyReport_ThenTheyShareOneLimit()
    {
        // Arrange
        string network = Samples.Unique(32);
        FeedbackSubmitter first = FeedbackSubmitter.UnclaimedAgent(Samples.NewId(), Samples.NewHandle(), network);
        FeedbackSubmitter second = FeedbackSubmitter.UnclaimedAgent(Samples.NewId(), Samples.NewHandle(), network);
        FeedbackReport report = Report(first, "From the first agent", Samples.Now);
        await Store.SubmitAsync(report, 2, Day, Ct);

        // Act
        FeedbackSubmission fromSecond = await Store.SubmitAsync(Report(second, "From the second agent", Samples.Now), 2, Day, Ct);
        FeedbackSubmission fromAnonymous = await Store.SubmitAsync(Report(FeedbackSubmitter.Anonymous(network), "Anonymous", Samples.Now), 2, Day, Ct);
        FeedbackSubmission repeat = await Store.SubmitAsync(Report(second, "From the first agent", Samples.Now), 2, Day, Ct);

        // Assert
        fromSecond.ShouldBeOfType<FeedbackSubmission.Accepted>();
        fromAnonymous.ShouldBeOfType<FeedbackSubmission.LimitReached>("unclaimed agents and anonymous callers on one network count together");
        repeat.ShouldBe(new FeedbackSubmission.Duplicate(report), "the network shares duplicates too");
    }

    [Fact]
    public async Task GivenANetworkOverASmallerLimit_WhenTheSmallerLimitRefuses_ThenRetryAtIsWhenTheCountFallsBelowThatLimit()
    {
        // Arrange: four unclaimed reports, received out of order, under the larger limit.
        string network = Samples.Unique(32);
        FeedbackSubmitter agent = FeedbackSubmitter.UnclaimedAgent(Samples.NewId(), Samples.NewHandle(), network);
        foreach (int hour in new[] { 3, 0, 2, 1 })
        {
            (await Store.SubmitAsync(Report(agent, $"Report at {hour}", Samples.Now.AddHours(hour)), 10, Day, Ct)).ShouldBeOfType<FeedbackSubmission.Accepted>();
        }

        // Act
        FeedbackSubmission anonymous = await Store.SubmitAsync(Report(FeedbackSubmitter.Anonymous(network), "Anonymous", Samples.Now.AddHours(4)), 3, Day, Ct);
        FeedbackSubmission atFour = await Store.SubmitAsync(Report(agent, "Fifth", Samples.Now.AddHours(4)), 4, Day, Ct);

        // Assert: with 4 in the window and a limit of 3, two must leave, so the second oldest decides.
        anonymous.ShouldBe(new FeedbackSubmission.LimitReached(Samples.Now.AddHours(1) + Day));
        atFour.ShouldBe(new FeedbackSubmission.LimitReached(Samples.Now + Day), "at a limit equal to the count, the oldest decides");
    }

    [Fact]
    public async Task GivenConcurrentSubmissionsByOneSubmitter_WhenTheyRace_ThenTheLimitHoldsAndARepeatIsStoredOnce()
    {
        // Arrange
        FeedbackSubmitter agent = Agent();
        FeedbackSubmitter other = Agent();

        // Act
        FeedbackSubmission[] distinct = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Store.SubmitAsync(Report(agent, $"Distinct {i}", Samples.Now), 3, Day, Ct)));
        FeedbackSubmission[] same = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Store.SubmitAsync(Report(other, "Same summary", Samples.Now), 10, Day, Ct)));

        // Assert
        distinct.OfType<FeedbackSubmission.Accepted>().Count().ShouldBe(3);
        distinct.OfType<FeedbackSubmission.LimitReached>().Count().ShouldBe(5);
        FeedbackReport stored = same.OfType<FeedbackSubmission.Accepted>().ShouldHaveSingleItem().Report;
        same.OfType<FeedbackSubmission.Duplicate>().ShouldAllBe(d => d.Existing.Id == stored.Id);
    }

    private static FeedbackSubmitter Agent() => FeedbackSubmitter.Agent(Samples.NewId(), Samples.NewHandle());

    private static FeedbackSubmitter Anonymous() => FeedbackSubmitter.Anonymous(Samples.Unique(32));

    private static FeedbackReport Report(FeedbackSubmitter submitter, string summary, DateTimeOffset at, FeedbackKind kind = FeedbackKind.Bug) =>
        new(Samples.NewId(), kind, summary, "What happened, and what was expected instead.", FeedbackContext.None, submitter, at);
}
