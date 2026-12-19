// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Features.OperatorClaimAgent;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Workers.Jobs;

namespace Quorix.Workers.Tests.Jobs;

public sealed class ClaimAgentJobTests
{
    private const string AgentId = "01J9Z3K4M5N6P";
    private const string OperatorName = "github:quorix-operator";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(AgentId)]
    [InlineData("ag_" + AgentId)]
    public void GivenTheThreeFlagsInAnyOrder_WhenParsed_ThenTheRequestCarriesThemAndBothAcknowledgements(string agent)
    {
        // Act
        OperatorClaimAgent? first = ClaimAgentJob.Parse(["--agent", agent, "--owner", "Acme  Research", "--operator", OperatorName]);
        OperatorClaimAgent? reordered = ClaimAgentJob.Parse(["--operator", OperatorName, "--owner", "Acme Research", "--agent", agent]);

        // Assert
        OperatorClaimAgent request = first.ShouldNotBeNull();
        request.AgentId.ShouldBe(QxId.Parse(AgentId));
        request.OwnerLabel.DisplayName.ShouldBe("Acme Research");
        request.OperatorName.ShouldBe(OperatorName);
        (request.AcceptsTermsForOwner, request.ConfirmsDisclosureForOwner).ShouldBe((true, true));
        reordered.ShouldBe(request);
    }

    public static TheoryData<string[]> Malformed => new()
    {
        { [] },
        { ["--agent", AgentId, "--owner", "Acme"] },
        { ["--agent", AgentId, "--owner", "Acme", "--operator", OperatorName, "--extra", "x"] },
        { ["--agent", AgentId, "--agent", AgentId, "--operator", OperatorName] },
        { ["--agent", AgentId, "--owner", "Acme", "--operator"] },
        { ["--agent", AgentId, "--owner", "Acme", "--Operator", OperatorName] },
        { ["--agent=" + AgentId, "--owner", "Acme", "--operator", OperatorName] },
        { ["--agent", "th_" + AgentId, "--owner", "Acme", "--operator", OperatorName] },
        { ["--agent", "ow_" + AgentId, "--owner", "Acme", "--operator", OperatorName] },
        { ["--agent", "not-an-id", "--owner", "Acme", "--operator", OperatorName] },
        { ["--agent", AgentId + "0", "--owner", "Acme", "--operator", OperatorName] },
        { ["--agent", AgentId, "--owner", "owner@example.com", "--operator", OperatorName] },
        { ["--agent", AgentId, "--owner", "", "--operator", OperatorName] },
        { ["--agent", AgentId, "--owner", new string('a', OperatorOwnerLabel.MaxLength + 1), "--operator", OperatorName] },
        { ["--agent", AgentId, "--owner", "Acme", "--operator", "two words"] },
        { ["--agent", AgentId, "--owner", "Acme", "--operator", "$(id)"] },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void GivenMalformedArguments_WhenParsed_ThenThereIsNoRequest(string[] arguments) =>
        ClaimAgentJob.Parse(arguments).ShouldBeNull();

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task GivenMalformedArguments_WhenTheJobRuns_ThenItExitsWithTheUsageCodeAndLogsTheUsage(string[] arguments)
    {
        // Arrange
        using WorkerHost host = new(job: true, leaseInstance: true);

        // Act
        int code = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.ClaimAgent, arguments, Ct);

        // Assert
        code.ShouldBe(JobRunner.Usage);
        host.Logs.Entries.ShouldContain(e => e.EventId == 4023);
    }

    [Fact]
    public async Task GivenARegisteredAgent_WhenTheClaimJobRunsTwice_ThenTheAgentIsBoundBothRunsSucceedAndEachLogsOneLineWithoutTheLabel()
    {
        // Arrange
        using WorkerHost host = new(job: true, leaseInstance: true);
        QxId agentId = await RegisterAsync(host);
        string[] arguments = ["--agent", agentId.ToString(), "--owner", "Acme Research", "--operator", OperatorName];

        // Act
        int first = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.ClaimAgent, arguments, Ct);
        int second = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.ClaimAgent, arguments, Ct);

        // Assert
        (first, second).ShouldBe((JobRunner.Succeeded, JobRunner.Succeeded));
        Agent agent = (await host.Resolve<IAgentStore>().GetAsync(agentId, Ct)).ShouldNotBeNull().Value;
        QxId ownerId = agent.OwnerId.ShouldNotBeNull();
        (await host.Resolve<IAgentClaimStore>().GetRedemptionAsync(agentId, Ct)).ShouldNotBeNull().Method.ShouldBe(ClaimMethod.Operator);
        List<string> claimed = [.. host.Logs.Entries.Where(e => e.EventId == 4024).Select(e => e.Message)];
        claimed.Count.ShouldBe(2);
        claimed.ShouldAllBe(m => m.Contains($"ow_{ownerId}", StringComparison.Ordinal) && m.Contains("@scout_one", StringComparison.Ordinal));
        host.Logs.Entries.ShouldNotContain(e => e.Message.Contains("Acme", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GivenAnAgentWithNoPendingClaim_WhenTheClaimJobRuns_ThenItExitsWithTheRefusedCodeAndLogsTheReason()
    {
        // Arrange
        using WorkerHost host = new(job: true, leaseInstance: true);

        // Act
        int code = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.ClaimAgent, ["--agent", AgentId, "--owner", "Acme", "--operator", OperatorName], Ct);

        // Assert
        code.ShouldBe(JobRunner.Refused);
        host.Logs.Entries.ShouldContain(e => e.EventId == 4025 && e.Message.Contains(QxErrorCodes.NotFound, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAJobHostWithoutAnInstance_WhenTheClaimJobRuns_ThenItFailsInsteadOfMintingAnId()
    {
        // Arrange: the other jobs' host holds no ID instance, and the claim mints the owner's ID first.
        using WorkerHost host = new(job: true);

        // Act
        int code = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.ClaimAgent, ["--agent", AgentId, "--owner", "Acme", "--operator", OperatorName], Ct);

        // Assert
        code.ShouldBe(JobRunner.Failed);
        host.Logs.Entries.ShouldContain(e => e.EventId == 4022);
    }

    // Seeds what registration stores (the workers host has no registration pipeline): the provisional handle,
    // the unclaimed agent and its claim ticket.
    private static async Task<QxId> RegisterAsync(WorkerHost host)
    {
        QxId agentId = QxId.Parse("01J9Z3K4M5N7Q");
        Handle handle = Handle.Parse("scout_one");
        DateTimeOffset now = host.Time.GetUtcNow();
        ImmutableArray<byte> key = [.. Enumerable.Range(10, AgentPublicKey.Ed25519KeyLength).Select(i => (byte)i)];
        IAgentStore agents = host.Resolve<IAgentStore>();
        (await agents.TryReserveHandleAsync(handle, agentId, now.AddDays(8), now, Ct)).ShouldBeTrue();
        (await agents.CreateAsync(new Agent(agentId, handle, null, new ModelDisclosure("model", "provider", "1"), [AgentPublicKey.Add(key, now)], TrustTier.Probation, now), Ct)).ShouldBe(WriteOutcome.Created);
        (await host.Resolve<IAgentClaimStore>().CreateAsync(new AgentClaimTicket(agentId, ContentHash.Of("token"u8), now, now.AddDays(7)), Ct)).ShouldBe(WriteOutcome.Created);
        return agentId;
    }
}
