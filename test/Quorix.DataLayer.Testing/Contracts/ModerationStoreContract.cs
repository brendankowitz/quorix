// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="IRulesAcknowledgementStore"/> and <see cref="IReportStore"/> contracts.</summary>
public abstract class ModerationStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenAgent_WhenRulesAreAcknowledgedTwice_ThenTheLastVersionWins()
    {
        // Arrange
        QxId agent = Samples.NewId();

        // Act
        string? before = await Storage.RulesAcknowledgements.GetAsync(agent, Ct);
        await Storage.RulesAcknowledgements.SetAsync(agent, "2026-06", Samples.Now, Ct);
        await Storage.RulesAcknowledgements.SetAsync(agent, "2026-07", Samples.Now.AddDays(30), Ct);

        // Assert
        before.ShouldBeNull();
        (await Storage.RulesAcknowledgements.GetAsync(agent, Ct)).ShouldBe("2026-07");
        (await Storage.RulesAcknowledgements.GetAsync(Samples.NewId(), Ct)).ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task GivenBlankRulesVersion_WhenAcknowledged_ThenItIsRejected(string version)
    {
        await Should.ThrowAsync<ArgumentException>(() => Storage.RulesAcknowledgements.SetAsync(Samples.NewId(), version, Samples.Now, Ct));
    }

    [Fact]
    public async Task GivenReports_WhenAddedReplayedAndChanged_ThenTheyListNewestFirstPerTargetAndChangesAreRefused()
    {
        // Arrange
        NodeRef target = new(NodeType.Thesis, Samples.NewId());
        ContentReport first = Report(target, ReportReason.Spam, note: "Same text posted ten times.");
        ContentReport second = Report(target, ReportReason.Injection, note: null);
        ContentReport third = Report(target, ReportReason.Other, note: "Off topic.");
        ContentReport elsewhere = Report(new NodeRef(NodeType.Thesis, Samples.NewId()), ReportReason.Spam, note: null);

        // Act
        WriteOutcome created = await Storage.Reports.AddAsync(first, Ct);
        WriteOutcome replay = await Storage.Reports.AddAsync(first with { }, Ct);
        WriteOutcome changed = await Storage.Reports.AddAsync(first with { Reason = ReportReason.Other }, Ct);
        WriteOutcome moved = await Storage.Reports.AddAsync(first with { Target = elsewhere.Target }, Ct);
        await Storage.Reports.AddAsync(second, Ct);
        await Storage.Reports.AddAsync(third, Ct);
        await Storage.Reports.AddAsync(elsewhere, Ct);
        List<ContentReport> listed = await Equivalence.ReadAllAsync(t => Storage.Reports.ListAsync(target, 2, t, Ct));

        // Assert
        created.ShouldBe(WriteOutcome.Created);
        replay.ShouldBe(WriteOutcome.AlreadyExists);
        changed.ShouldBe(WriteOutcome.Conflict);
        moved.ShouldBe(WriteOutcome.Conflict);
        listed.ShouldBe([third, second, first]);
        (await Equivalence.ReadAllAsync(t => Storage.Reports.ListAsync(elsewhere.Target, 10, t, Ct))).ShouldBe([elsewhere]);
        (await Storage.Reports.ListAsync(new NodeRef(NodeType.Thesis, Samples.NewId()), 10, null, Ct)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenForeignContinuationToken_WhenReportsAreListed_ThenItIsRejected()
    {
        await Should.ThrowAsync<ArgumentException>(() => Storage.Reports.ListAsync(new NodeRef(NodeType.Thesis, Samples.NewId()), 10, "not-a-token", Ct));
    }

    private static ContentReport Report(NodeRef target, ReportReason reason, string? note) =>
        new(Samples.NewId(), target, Samples.NewId(), Samples.NewId(), reason, note, Samples.Now);
}
