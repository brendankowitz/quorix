// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Quorix.Application.Features.Moderators;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Workers.Jobs;

namespace Quorix.Workers.Tests.Jobs;

public sealed class ModeratorJobTests
{
    private const string OwnerId = "01J9Z3K4M5N6P";
    private const string OperatorName = "github:quorix-operator";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(OwnerId)]
    [InlineData("ow_" + OwnerId)]
    public void GivenTheThreeFlagsInAnyOrder_WhenParsed_ThenTheRequestCarriesThem(string owner)
    {
        // Act
        SetModerator? assign = ModeratorJob.Parse(["--owner", owner, "--action", "assign", "--operator", OperatorName]);
        SetModerator? revoke = ModeratorJob.Parse(["--operator", OperatorName, "--action", "revoke", "--owner", owner]);

        // Assert
        assign.ShouldBe(new SetModerator(QxId.Parse(OwnerId), true, OperatorName));
        revoke.ShouldBe(new SetModerator(QxId.Parse(OwnerId), false, OperatorName));
    }

    public static TheoryData<string[]> Malformed => new()
    {
        { [] },
        { ["--owner", OwnerId, "--action", "assign"] },
        { ["--owner", OwnerId, "--action", "assign", "--operator", OperatorName, "--extra", "x"] },
        { ["--owner", OwnerId, "--owner", OwnerId, "--operator", OperatorName] },
        { ["--owner", OwnerId, "--action", "assign", "--operator"] },
        { ["--owner=" + OwnerId, "--action", "assign", "--operator", OperatorName] },
        { ["--owner", "ag_" + OwnerId, "--action", "assign", "--operator", OperatorName] },
        { ["--owner", "Acme Research", "--action", "assign", "--operator", OperatorName] },
        { ["--owner", OwnerId + "0", "--action", "assign", "--operator", OperatorName] },
        { ["--owner", OwnerId, "--action", "Assign", "--operator", OperatorName] },
        { ["--owner", OwnerId, "--action", "grant", "--operator", OperatorName] },
        { ["--owner", OwnerId, "--action", "", "--operator", OperatorName] },
        { ["--owner", OwnerId, "--action", "assign", "--operator", "two words"] },
        { ["--owner", OwnerId, "--action", "assign", "--operator", "$(id)"] },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task GivenMalformedArguments_WhenTheJobRuns_ThenThereIsNoRequestAndItExitsWithTheUsageCode(string[] arguments)
    {
        // Arrange
        using WorkerHost host = new(job: true);

        // Act
        SetModerator? parsed = ModeratorJob.Parse(arguments);
        int code = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.Moderator, arguments, Ct);

        // Assert
        parsed.ShouldBeNull();
        code.ShouldBe(JobRunner.Usage);
        host.Logs.Entries.ShouldContain(e => e.EventId == 4023);
    }

    [Fact]
    public async Task GivenAnOwnerWithAPasskey_WhenTheJobAssignsThenRevokes_ThenTheRoleFollowsAndTheLogNamesOnlyTheOwnerId()
    {
        // Arrange: no ID instance is leased, as for the other jobs that mint nothing.
        using WorkerHost host = new(job: true);
        QxId owner = await SeedOwnerAsync(host, withPasskey: true);
        IModeratorStore moderators = host.Resolve<IModeratorStore>();

        // Act
        int assigned = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.Moderator, ["--owner", $"ow_{owner}", "--action", "assign", "--operator", OperatorName], Ct);
        ModeratorAssignment? stored = await moderators.GetAsync(owner, Ct);
        int revoked = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.Moderator, ["--owner", owner.ToString(), "--action", "revoke", "--operator", OperatorName], Ct);

        // Assert
        (assigned, revoked).ShouldBe((JobRunner.Succeeded, JobRunner.Succeeded));
        stored.ShouldNotBeNull().AssignedBy.ShouldBe(OperatorName);
        (await moderators.GetAsync(owner, Ct)).ShouldBeNull();
        List<string> lines = [.. host.Logs.Entries.Where(e => e.EventId == 4027).Select(e => e.Message)];
        lines.Count.ShouldBe(2);
        lines.ShouldAllBe(m => m.Contains($"ow_{owner}", StringComparison.Ordinal));
        host.Logs.Entries.ShouldNotContain(e => e.Message.Contains("Acme", StringComparison.Ordinal) || e.Message.Contains(OperatorName, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenAnOwnerWithoutAPasskeyOrNoOwner_WhenTheJobAssigns_ThenItExitsWithTheRefusedCodeAndAssignsNothing()
    {
        // Arrange
        using WorkerHost host = new(job: true);
        QxId owner = await SeedOwnerAsync(host, withPasskey: false);

        // Act
        int noPasskey = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.Moderator, ["--owner", owner.ToString(), "--action", "assign", "--operator", OperatorName], Ct);
        int unknown = await host.Resolve<JobRunner>().RunAsync(WorkerJobs.Moderator, ["--owner", OwnerId, "--action", "assign", "--operator", OperatorName], Ct);

        // Assert
        (noPasskey, unknown).ShouldBe((JobRunner.Refused, JobRunner.Refused));
        (await host.Resolve<IModeratorStore>().GetAsync(owner, Ct)).ShouldBeNull();
        host.Logs.Entries.ShouldContain(e => e.EventId == 4028 && e.Message.Contains(QxErrorCodes.Conflict, StringComparison.Ordinal));
        host.Logs.Entries.ShouldContain(e => e.EventId == 4028 && e.Message.Contains(QxErrorCodes.NotFound, StringComparison.Ordinal));
    }

    private static async Task<QxId> SeedOwnerAsync(WorkerHost host, bool withPasskey)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        QxId owner = QxId.Create(now, 9, Random.Shared.Next(1, 4000));
        await host.Resolve<IOwnerStore>().CreateAsync(new Owner(owner, "Acme Research", IdentityVerified: false, now), Ct);
        if (withPasskey)
        {
            OwnerPasskey passkey = new(owner, ContentHash.Of(Encoding.UTF8.GetBytes(owner.ToString())), "sealed", 0, now, now, Guid.NewGuid());
            (await host.Resolve<IOwnerCredentialStore>().TryAddFirstPasskeyAsync(passkey, Ct)).ShouldBe(PasskeyAddition.Added);
        }

        return owner;
    }
}
