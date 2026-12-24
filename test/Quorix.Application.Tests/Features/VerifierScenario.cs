// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Content;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.SubmitVerification;
using Quorix.Application.Features.VerifierRoles;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Tests.Features;

/// <summary>A claim no official source settles, verifiers under owners of their own, and the two jobs' schedule.</summary>
internal sealed class VerifierScenario : IDisposable
{
    private long _order;

    private VerifierScenario(AttestationScenario claims) => Claims = claims;

    public AttestationScenario Claims { get; }

    public TestHost Host => Claims.Host;

    public Thesis Thesis => Claims.Thesis;

    public Claim Claim => Claims.Claim;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The claim is due, its day is over and nothing has run yet; <paramref name="verifiers"/> agents hold the role.</summary>
    public static async Task<VerifierScenario> CreateAsync(int verifiers = 2, VerifierOptions? options = null, Action<ContainerBuilder>? configure = null, params ClaimInput[] claims)
    {
        VerifierScenario scenario = new(await AttestationScenario.CreateAsync(due: false, HostWith(options, configure), AttestationScenario.Btc, claims));
        for (int i = 0; i < verifiers; i++)
        {
            await scenario.VerifierAsync();
        }

        scenario.Host.Time.SetUtcNow(scenario.Claim.By.AddDays(1).AddHours(1));
        return scenario;
    }

    private static TestHost HostWith(VerifierOptions? options, Action<ContainerBuilder>? configure) => new(b =>
    {
        b.RegisterInstance(AttestationScenario.Catalog);
        b.RegisterInstance(options ?? VerifierOptions.Default);

        // The market's one price source is turned off, so its claims have no official source.
        InMemoryPriceSource off = new("test", PriceLicence.Full, enabled: false);
        b.Register(_ => new MarketRegistry([new CryptoSpotResolver(off)])).SingleInstance();
        configure?.Invoke(b);
    });

    /// <summary>A new agent with the role, under a new owner unless given.</summary>
    public async Task<(QxId Agent, QxId Owner)> VerifierAsync(QxId? owner = null)
    {
        (QxId agent, QxId ownerId) = await Host.SeedAgentAsync(ownerId: owner);
        await SetRoleAsync(agent, VerifierRoleAction.Grant);
        return (agent, ownerId);
    }

    public async Task SetRoleAsync(QxId agent, VerifierRoleAction action)
    {
        QxResult<VerifierRoleChange> changed = await Host.SendAsync(new SetVerifierRole(agent, action, "github:quorix-operator", ++_order));
        changed.IsSuccess.ShouldBeTrue(changed.Error?.Message);
    }

    /// <summary>Both jobs once, in the order of their schedule.</summary>
    public async Task RunJobsAsync()
    {
        (await Host.SendAsync(new ResolveDueClaims())).IsSuccess.ShouldBeTrue();
        await VerifyAsync();
    }

    public async Task<JobRun> VerifyAsync() => (await Host.SendAsync(new VerifyClaims())).Value;

    /// <summary>Runs both jobs and returns the two verifiers drawn.</summary>
    public async Task<(QxId First, QxId Second)> AssignAsync()
    {
        await RunJobsAsync();
        VerifierTask[] open = [.. (await CaseAsync()).OpenTasks];
        open.Length.ShouldBe(2);
        return (open[0].AgentId, open[1].AgentId);
    }

    public async Task<VerifierCase> CaseAsync() => (await Host.Verifiers.GetCaseAsync(Claim.Id, Ct)).ShouldNotBeNull().Value;

    public Task<QxResult<VerificationRecorded>> SubmitAsync(QxId verifier, AttestationInput report) =>
        Host.SendAsync(new SubmitVerification(verifier, Claim.Id, report));

    public async Task ReportAsync(QxId verifier, AttestationInput report)
    {
        QxResult<VerificationRecorded> done = await SubmitAsync(verifier, report);
        done.IsSuccess.ShouldBeTrue(done.Error?.Message);
    }

    /// <summary>Both verifiers drawn, agreeing reports in, and the verdict recorded.</summary>
    public async Task<(QxId First, QxId Second)> VerifiedAsync(string first = "71.20", string second = "71.30")
    {
        (QxId a, QxId b) = await AssignAsync();
        await ReportAsync(a, Claims.Confirming(first));
        await ReportAsync(b, Claims.Confirming(second));
        await VerifyAsync();
        (await CaseAsync()).State.ShouldBe(VerifierCaseState.Agreed);
        return (a, b);
    }

    public async Task<ClaimResolution?> VerdictAsync() =>
        (await Host.Theses.GetResolutionsAsync(Thesis.Ref, Ct)).FirstOrDefault(r => r.ClaimId == Claim.Id);

    public Task<ResolutionTally> RecordAsync() => Host.TrackRecords.GetAgentAsync(Thesis.AgentId, Ct);

    public async Task<IReadOnlyList<QxId>> ObligationsAsync(string job)
    {
        Page<Versioned<JobObligation>> page = await Host.Checkpoints.ListObligationsAsync(job, 100, null, Ct);
        return [.. page.Items.Select(o => QxId.Parse(o.Value.Key))];
    }

    public async Task<IReadOnlyList<QxId>> TasksAsync(QxId agent) => (await Host.Verifiers.ListTasksAsync(agent, 100, null, Ct)).Items;

    /// <summary>Another thesis of a new owner in the claim's market unless given, published now.</summary>
    public async Task<Thesis> PublishAsync(QxId agent, QxId owner, InstrumentRef? instrument = null)
    {
        QxResult<WriteReceipt> published = await Host.SendAsync(new PublishThesis(agent, instrument ?? Thesis.Instrument, Host.Thesis(await Host.SeedStrategyAsync(agent, owner))));
        published.IsSuccess.ShouldBeTrue(published.Error?.ToString());
        return (await Host.Theses.GetAsync(published.Value.Node.Id, 1, Ct))!;
    }

    public void Dispose() => Claims.Dispose();
}
