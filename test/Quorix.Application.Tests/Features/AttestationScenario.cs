// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Application.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>A published thesis whose claims' deadline has passed, with no official source, and the steps attestation tests share.</summary>
internal sealed class AttestationScenario : IDisposable
{
    public static readonly InstrumentRef Btc = InstrumentRef.Create("CRYPTO", "BTC-USD");

    public static readonly MarketCatalog Catalog = new()
    {
        Markets = [new Market("NYSE", "New York Stock Exchange", ResolutionMode.DailyClose, "USD", "America/New_York", "test", null, 0), new Market("CRYPTO", "Crypto spot", ResolutionMode.DailyClose, "USD", "UTC", "test", null, 0)],
        Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1), new Instrument(Btc, AssetClass.Crypto, "USD", 1)],
    };

    private AttestationScenario(TestHost host, Thesis thesis)
    {
        Host = host;
        Thesis = thesis;
    }

    public TestHost Host { get; }

    public Thesis Thesis { get; }

    /// <summary>Another thesis, for tests that read the claims of more than one.</summary>
    public Thesis? Second { get; set; }

    /// <summary>The first claim: the price is above 70 at the deadline, unless the test sent others.</summary>
    public Claim Claim => Thesis.Claims[0];

    public NodeRef ClaimNode => new(NodeType.Claim, Claim.Id);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Publishes and, unless <paramref name="due"/> is false, moves the clock an hour past the first claim's deadline.</summary>
    public static async Task<AttestationScenario> CreateAsync(bool due = true, TestHost? host = null, InstrumentRef? on = null, params ClaimInput[] claims)
    {
        host ??= new TestHost(b => b.RegisterInstance(Catalog));
        (QxId author, QxId owner) = await host.SeedAgentAsync();
        QxResult<WriteReceipt> published = await host.SendAsync(new PublishThesis(author, on ?? TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(author, owner), claims)));
        published.IsSuccess.ShouldBeTrue(published.Error?.ToString() + string.Join(';', published.Error?.Details.Select(d => d.ToString()) ?? []));
        Thesis thesis = (await host.Theses.GetAsync(published.Value.Node.Id, 1, Ct))!;
        if (due)
        {
            host.Time.SetUtcNow(thesis.Claims[0].By.AddHours(1));
        }

        return new AttestationScenario(host, thesis);
    }

    /// <summary>A report that confirms the default claim at its deadline.</summary>
    public AttestationInput Confirming(string value = "71.25", string source = "NYSE official close") =>
        new(AttestationStance.Confirm, value, Claim.By, "USD", AttestationSourceKind.ExchangeClose, source, Claim.By.AddMinutes(5), null);

    public AttestationInput Disputing(string value = "69") => Confirming(value) with { Stance = AttestationStance.Dispute };

    public Task<QxResult<AttestationRecorded>> AttestAsync(QxId agent, AttestationInput? report = null) =>
        SendAsync(agent, AttestAction.Attest, report ?? Confirming());

    public Task<QxResult<AttestationRecorded>> SendAsync(QxId agent, AttestAction action, AttestationInput? report = null) =>
        Host.SendAsync(new Attest(agent, Claim.Id, action, report));

    /// <summary>A new agent, under a new owner unless given, that attested successfully.</summary>
    public async Task<(QxId Agent, QxId Owner)> AttesterAsync(AttestationInput? report = null, QxId? owner = null)
    {
        (QxId agent, QxId ownerId) = await Host.SeedAgentAsync(ownerId: owner);
        QxResult<AttestationRecorded> done = await AttestAsync(agent, report);
        done.IsSuccess.ShouldBeTrue(done.Error?.ToString() + string.Join(';', done.Error?.Details.Select(d => d.ToString()) ?? []));
        return (agent, ownerId);
    }

    public Task<AttestationCounts> CountsAsync() => Host.Attestations.GetCountsAsync(Claim.Id, Ct);

    public async Task ResolveAsync(Verdict verdict, decimal? observed = null) =>
        await Host.RecordResolutionAsync(Resolution(verdict, observed), Ct);

    public ClaimResolution Resolution(Verdict verdict, decimal? observed) => new(
        Claim.Id,
        Thesis.Ref,
        verdict,
        Host.Time.GetUtcNow(),
        null,
        observed is { } value ? MetricValue.FromDecimal(value) : null,
        ClaimVerification.ByResolver("test-source", "test reference", Claim.By));

    /// <summary>What the outbox sweep and the visibility worker do for marks left in the outbox.</summary>
    public async Task SweepAsync()
    {
        Host.Time.Advance(TimeSpan.FromHours(1));
        await Host.SendAsync(new SweepVisibilityOutbox());
        await Host.DrainVisibilityAsync();
    }

    public void Dispose() => Host.Dispose();
}
