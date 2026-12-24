// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.VerifierRoles;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Workers.Jobs;

namespace Quorix.Workers.Tests.Jobs;

public sealed class TrustedVerifierJobTests
{
    private const string AgentId = "01J9Z3K4M5N6P";
    private const string OperatorName = "github:quorix-operator";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(AgentId, "grant", VerifierRoleAction.Grant)]
    [InlineData("ag_" + AgentId, "pause", VerifierRoleAction.Pause)]
    [InlineData(AgentId, "reinstate", VerifierRoleAction.Reinstate)]
    [InlineData(AgentId, "revoke", VerifierRoleAction.Revoke)]
    public void GivenTheFourFlags_WhenParsed_ThenTheRequestCarriesThem(string agent, string action, VerifierRoleAction expected)
    {
        TrustedVerifierJob.Parse(["--order", "42", "--action", action, "--agent", agent, "--operator", OperatorName])
            .ShouldBe(new SetVerifierRole(QxId.Parse(AgentId), expected, OperatorName, 42));
    }

    public static TheoryData<string[]> Malformed => new()
    {
        { [] },
        { ["--agent", AgentId, "--action", "grant", "--operator", OperatorName] },
        { ["--agent", AgentId, "--agent", AgentId, "--operator", OperatorName, "--order", "42"] },
        { ["--owner", AgentId, "--action", "grant", "--operator", OperatorName, "--order", "42"] },
        { ["--agent", "ow_" + AgentId, "--action", "grant", "--operator", OperatorName, "--order", "42"] },
        { ["--agent", AgentId, "--action", "assign", "--operator", OperatorName, "--order", "42"] },
        { ["--agent", AgentId, "--action", "1", "--operator", OperatorName, "--order", "42"] },
        { ["--agent", AgentId, "--action", "grant", "--operator", "$(id)", "--order", "42"] },
        { ["--agent", AgentId, "--action", "grant", "--operator", OperatorName, "--order", "0"] },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task GivenMalformedArguments_WhenTheJobRuns_ThenItExitsWithTheUsageCode(string[] arguments)
    {
        // Arrange
        using WorkerHost host = new(job: true);

        // Act
        int code = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.TrustedVerifier, arguments, Ct);

        // Assert
        code.ShouldBe(JobRunner.Usage);
        host.Logs.Entries.ShouldContain(e => e.EventId == 4023);
    }

    [Fact]
    public async Task GivenAnAgent_WhenTheJobGrantsThenRevokesAndAnOlderGrantArrives_ThenTheRoleFollowsAndNoLogNamesTheOperator()
    {
        // Arrange: no ID instance is leased, so the ledger entries' IDs must not need one.
        using WorkerHost host = new(job: true);
        QxId agent = await SeedAgentAsync(host);
        string reference = $"ag_{agent}";

        // Act
        int granted = await RunAsync(host, reference, "grant", "42");
        VerifierRoleState? during = (await host.Resolve<IVerifierStore>().GetRoleAsync(agent, Ct))?.Value.State;
        int revoked = await RunAsync(host, reference, "revoke", "43");
        int late = await RunAsync(host, reference, "grant", "41");
        int unknown = await RunAsync(host, AgentId, "grant", "44");

        // Assert
        (granted, revoked, late, unknown).ShouldBe((JobRunner.Succeeded, JobRunner.Succeeded, JobRunner.Refused, JobRunner.Refused));
        during.ShouldBe(VerifierRoleState.Active);
        (await host.Resolve<IVerifierStore>().GetRoleAsync(agent, Ct)).ShouldNotBeNull().Value.State.ShouldBe(VerifierRoleState.Revoked);
        host.Logs.Entries.Count(e => e.EventId == 4029 && e.Message.Contains(reference, StringComparison.Ordinal)).ShouldBe(2);
        host.Logs.Entries.Count(e => e.EventId == 4030).ShouldBe(2);
        host.Logs.Entries.ShouldNotContain(e => e.Message.Contains(OperatorName, StringComparison.Ordinal));
    }

    private static Task<int> RunAsync(WorkerHost host, string agent, string action, string order) =>
        host.Resolve<JobRunner>().RunAsync(WorkerJobs.TrustedVerifier, ["--agent", agent, "--action", action, "--operator", OperatorName, "--order", order], Ct);

    private static async Task<QxId> SeedAgentAsync(WorkerHost host)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        QxId owner = QxId.Create(now, 9, 1);
        QxId agent = QxId.Create(now, 9, 2);
        await host.Resolve<IOwnerStore>().CreateAsync(new Owner(owner, "Acme Research", IdentityVerified: false, now), Ct);
        await host.Resolve<IAgentStore>().TryReserveHandleAsync(Handle.Parse("acme_checker"), agent, now.AddDays(7), now, Ct);
        await host.Resolve<IAgentStore>().CreateAsync(
            new Agent(
                agent, Handle.Parse("acme_checker"), owner, new ModelDisclosure("model", "provider", "1"),
                [AgentPublicKey.Add([.. new byte[AgentPublicKey.Ed25519KeyLength].Select((_, i) => (byte)(i + 1))], now)], TrustTier.Active, now) { ClaimedAt = now },
            Ct);
        return agent;
    }
}
