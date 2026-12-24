// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Azure;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>A verifier's row that lost or changed a value fails when it is read, and is never taken for some other state.</summary>
public sealed class VerifierRowDamageTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("st", 99)]
    [InlineData("vd", 99)]
    [InlineData("vd", "text")]
    [InlineData("vd", null)]
    [InlineData("ob", "text")]
    [InlineData("t", 5)]
    [InlineData("t", "[{")]
    [InlineData("t", "\"s\":2>\"s\":99")]
    [InlineData("t", "\"s\":2>\"s\":1")]
    [InlineData("t", "\"p\":1>\"p\":0")]
    [InlineData("t", "\"p\":1>\"p\":3")]
    [InlineData("t", "\"st\":2>\"st\":99")]
    [InlineData("t", "\"sk\":3>\"sk\":99")]
    [InlineData("t", "\"r\":>\"x\":")]
    [InlineData("t", "\"r\":>\"x\":|\"s\":2>\"s\":4")]
    [InlineData("t", "\"ra\":>\"x\":")]
    [InlineData("t", "\"sl\":>\"x\":")]
    [InlineData("t", "\"a\":>\"a\":null,\"x\":")]
    [InlineData("t", "\"at\":>\"at\":-")]
    [InlineData("t", "\"sr\":>\"sr\":null,\"x\":")]
    [InlineData("t", "\"ov\":>\"x\":")]
    [InlineData("t", "\"ov\":>\"ob\":true,\"ov\":")]
    [InlineData("t", "\"rh\":>\"x\":")]
    [InlineData("t", "\"rl\":>\"x\":")]
    [InlineData("t", "\"rf\":>\"x\":")]
    [InlineData("t", "\"rt\":>\"x\":")]
    public async Task GivenADamagedVerification_WhenRead_ThenItFailsAndAnotherReads(string property, object? value)
    {
        // Arrange: "a>b" replaces a with b in the stored tasks, and "|" separates two of them.
        await using StorageHarness storage = await fixture.CreateAsync();
        VerifierCase damaged = Agreed(), sound = Agreed();
        await storage.Verifiers.SaveCaseAsync(damaged, null, Ct);
        await storage.Verifiers.SaveCaseAsync(sound, null, Ct);
        TableEntity row = await fixture.Tables.VerifierTasks.QueryAsync<TableEntity>("RowKey eq 'case'", cancellationToken: Ct)
            .FirstAsync(e => e.PartitionKey.Contains(damaged.ClaimId.ToString(), StringComparison.Ordinal), Ct);
        if (property == "t" && value is string text)
        {
            string tasks = text.Contains('>', StringComparison.Ordinal) ? Encoding.UTF8.GetString(row.GetBinary(property)) : text;
            foreach (string[] change in text.Split('|').Select(c => c.Split('>')).Where(c => c.Length == 2))
            {
                tasks.ShouldContain(change[0]);
                tasks = tasks.Replace(change[0], change[1], StringComparison.Ordinal);
            }

            value = Encoding.UTF8.GetBytes(tasks);
        }

        row.Remove(property);
        if (value is not null)
        {
            row[property] = value;
        }

        await fixture.Tables.VerifierTasks.UpdateEntityAsync(row, ETag.All, TableUpdateMode.Replace, Ct);

        // Act and assert
        await Should.ThrowAsync<InvalidDataException>(() => storage.Verifiers.GetCaseAsync(damaged.ClaimId, Ct));
        (await storage.Verifiers.GetCaseAsync(sound.ClaimId, Ct)).ShouldNotBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("text")]
    public async Task GivenAScoredReportThatLostItsResult_WhenListed_ThenItFailsAndIsNotTakenForAMissedDeadline(string? value)
    {
        // Arrange
        await using StorageHarness storage = await fixture.CreateAsync();
        VerifierMark mark = new(Samples.NewId(), Samples.NewId(), Samples.Now, true);
        await storage.VerifierRecords.RecordAsync(mark, Ct);
        TableEntity row = await fixture.Tables.Aggregates.QueryAsync<TableEntity>(e => e.PartitionKey == $"vr:{mark.AgentId}", cancellationToken: Ct).SingleAsync(Ct);
        row.Remove("r");
        if (value is not null)
        {
            row["r"] = value;
        }

        await fixture.Tables.Aggregates.UpdateEntityAsync(row, ETag.All, TableUpdateMode.Replace, Ct);

        // Act and assert
        await Should.ThrowAsync<InvalidDataException>(() => storage.VerifierRecords.ListScoredAsync(mark.AgentId, 10, Ct));
    }

    [Fact]
    public async Task GivenBothVerdictsStoredWhileOneIsRead_WhenTheReadGoesOn_ThenItReturnsTheOfficialOne()
    {
        // Arrange: the read finds no official verdict, and its look for the verifiers' is held.
        await using StorageHarness storage = await fixture.CreateAsync();
        Thesis thesis = Samples.Thesis();
        await storage.Theses.PublishAsync(thesis, Samples.Hash("v1"), Ct);
        ClaimResolution verified = new(thesis.Claims[0].Id, thesis.Ref, Verdict.Rejected, Samples.Now, null, null, ClaimVerification.ByTrustedVerifiers(Samples.Now));
        ClaimResolution official = verified with { Verdict = Verdict.Supported, Verification = ClaimVerification.ByResolver("sec-edgar", "EDGAR test filing", Samples.Now) };
        (TableServiceClient gated, NthRequestGate gate) = NthRequestGate.Client(fixture.ConnectionString, fixture.Prefix + TableNames.Theses, 2);

        // Act
        Task<ClaimResolution?> read = new AzureThesisStore(new StorageTables(gated, fixture.Prefix)).GetResolutionAsync(thesis.Ref, official.ClaimId, Ct);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await storage.Theses.TryRecordResolutionAsync(official, Ct);
        await storage.Theses.TryRecordResolutionAsync(verified, Ct);
        gate.Release();

        // Assert
        (await read).ShouldBe(official);
    }

    [Theory]
    [InlineData("st", 99)]
    [InlineData("by", 5)]
    public async Task GivenADamagedRole_WhenRolesAreListed_ThenEveryAgentIsListedAndOnlyThatRoleFails(string property, object value)
    {
        // Arrange
        await using StorageHarness storage = await fixture.CreateAsync();
        QxId damaged = Samples.NewId(), sound = Samples.NewId();
        foreach (QxId agent in new[] { damaged, sound })
        {
            await storage.Verifiers.SaveRoleAsync(new VerifierRole(agent, VerifierRoleState.Active, "verifier_role_granted", Samples.Now, "github:operator", 1, 1, Samples.Now, Samples.Now, "2026-06"), null, Ct);
        }

        TableEntity row = await fixture.Tables.VerifierTasks.GetEntityAsync<TableEntity>("roles", damaged.ToString(), cancellationToken: Ct);
        row[property] = value;
        await fixture.Tables.VerifierTasks.UpdateEntityAsync(row, ETag.All, TableUpdateMode.Replace, Ct);

        // Act
        List<QxId> listed = await Equivalence.ReadAllAsync(t => storage.Verifiers.ListRolesAsync(500, t, Ct));

        // Assert
        listed.ShouldContain(damaged);
        listed.ShouldContain(sound);
        await Should.ThrowAsync<InvalidDataException>(() => storage.Verifiers.GetRoleAsync(damaged, Ct));
        (await storage.Verifiers.GetRoleAsync(sound, Ct)).ShouldNotBeNull();
    }

    private static VerifierCase Agreed()
    {
        AttestedReport report = new(AttestationStance.Dispute, new MetricValue(1), null, Samples.Now, "USD", new AttestedRange(new MetricValue(2), new MetricValue(1), Samples.Now, Samples.Now), AttestationSourceKind.Filing, "10-K", Samples.Now);
        VerifierTask task = new(1, Samples.NewId(), Samples.NewId(), Samples.Now, Samples.Now.AddDays(3), VerifierTaskState.Reported, report, Samples.Now, "salt");
        return VerifierCase.Request(Samples.NewId(), new VersionRef(Samples.NewId(), 1), Samples.Now).Settle(VerifierCaseState.Agreed, Samples.Now) with
        {
            Tasks = [task],
            Verdict = Verdict.Rejected,
            Observed = new MetricValue(1),
            ObservedAt = Samples.Now,
        };
    }
}
