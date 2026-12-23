// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Data.Tables;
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
    [InlineData("t", "[{")]
    [InlineData("t", "\"s\":2>\"s\":99")]
    [InlineData("t", "\"s\":2>\"s\":1")]
    [InlineData("t", "\"p\":1>\"p\":0")]
    [InlineData("t", "\"p\":1>\"p\":3")]
    [InlineData("t", "\"st\":2>\"st\":99")]
    [InlineData("t", "\"sk\":3>\"sk\":99")]
    [InlineData("t", "\"r\":>\"x\":")]
    public async Task GivenADamagedVerification_WhenRead_ThenItFailsAndAnotherReads(string property, object value)
    {
        // Arrange: "a>b" replaces a with b in the stored text.
        await using StorageHarness storage = await fixture.CreateAsync();
        VerifierCase damaged = Agreed(), sound = Agreed();
        await storage.Verifiers.SaveCaseAsync(damaged, null, Ct);
        await storage.Verifiers.SaveCaseAsync(sound, null, Ct);
        TableEntity row = await fixture.Tables.VerifierTasks.QueryAsync<TableEntity>("RowKey eq 'case'", cancellationToken: Ct)
            .FirstAsync(e => e.PartitionKey.Contains(damaged.ClaimId.ToString(), StringComparison.Ordinal), Ct);
        if (value is string text && text.Split('>') is [var from, var to])
        {
            row.GetString(property).ShouldContain(from);
            value = row.GetString(property).Replace(from, to, StringComparison.Ordinal);
        }

        row[property] = value;
        await fixture.Tables.VerifierTasks.UpdateEntityAsync(row, ETag.All, TableUpdateMode.Replace, Ct);

        // Act and assert
        await Should.ThrowAsync<InvalidDataException>(() => storage.Verifiers.GetCaseAsync(damaged.ClaimId, Ct));
        (await storage.Verifiers.GetCaseAsync(sound.ClaimId, Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task GivenADamagedRole_WhenRolesAreListed_ThenEveryAgentIsListedAndOnlyThatRoleFails()
    {
        // Arrange
        await using StorageHarness storage = await fixture.CreateAsync();
        QxId damaged = Samples.NewId(), sound = Samples.NewId();
        foreach (QxId agent in new[] { damaged, sound })
        {
            await storage.Verifiers.SaveRoleAsync(new VerifierRole(agent, VerifierRoleState.Active, "verifier_role_granted", Samples.Now, "github:operator", 1, 1, Samples.Now, "2026-06"), null, Ct);
        }

        TableEntity row = await fixture.Tables.VerifierTasks.GetEntityAsync<TableEntity>("roles", damaged.ToString(), cancellationToken: Ct);
        row["st"] = 99;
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
        AttestedReport report = new(AttestationStance.Dispute, new MetricValue(1), null, Samples.Now, "USD", null, AttestationSourceKind.Filing, "10-K", Samples.Now);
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
