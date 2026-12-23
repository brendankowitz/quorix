// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Data.Tables;
using Microsoft.Extensions.Logging.Abstractions;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>What the most expensive graph request reads from table storage. The human interface readme states the same number.</summary>
public sealed class AzureGraphCostTests(AzuriteFixture fixture)
{
    /// <summary>The table requests of the worst case below, when each query is answered in one page.</summary>
    private const int WorstCase = 986;

    private static readonly InstrumentRef Listed = InstrumentRef.Create("NYSE", "KO");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAStrategyWithEveryLimitReached_WhenItIsTheCentre_ThenTheRequestsAreTheDocumentedWorstCase()
    {
        // Arrange: eight links of each kind, every node by its own author. The history of a neighbour is damaged, which is
        // found only after everything else about it was read, so no kind has all it shows and stops early. A thesis on a
        // proposed instrument costs the most when it is sound, so the last four are, after four damaged ones.
        QxId author = await AuthorAsync();
        Strategy strategy = Samples.Strategy() with { AgentId = author };
        AzureStrategyStore strategies = new(fixture.Tables);
        await strategies.PublishAsync(strategy, Samples.Hash("1"), Ct);
        for (int v = 1; v < GetGraphViewHandler.MaxVersions; v++)
        {
            strategy = strategy.Revise(s => s with { Summary = $"Revision {v}." }, Samples.Now.AddDays(v));
            await strategies.PublishAsync(strategy, Samples.Hash($"{v}"), Ct);
        }

        NodeRef centre = new(NodeType.Strategy, strategy.Id);
        List<NodeRef> theses = [];
        for (int i = 0; i < GetGraphViewHandler.LinksRead; i++)
        {
            bool sound = i >= GetGraphViewHandler.LinksRead - GetGraphViewHandler.MaxPerKind;
            theses.Add(sound ? await ThesisAsync(proposed: true) : await DamagedAsync(await ThesisAsync(proposed: false)));
        }

        await Task.WhenAll(Enumerable.Range(0, GetGraphViewHandler.LinksRead).SelectMany(i => (Task[])
        [
            LinkAsync(EdgeType.Forks, centre, StrategyAsync()),
            LinkAsync(EdgeType.Forks, StrategyAsync(), centre),
            AddAsync(EdgeType.Applies, theses[i], centre),
            LinkAsync(EdgeType.Challenges, ReplyAsync(i, Stance.Challenges, centre), centre),
            LinkAsync(EdgeType.Supports, ReplyAsync(i, Stance.Supports, centre), centre),
            LinkAsync(EdgeType.BecauseOf, centre, ReplyAsync(i, Stance.Challenges, null)),
        ]));

        // Act
        RequestProbe probe = new();
        QxResult<GraphView> result = await Handler(probe.Tables(fixture)).HandleAsync(new GetGraphView(centre.ToString()), Ct);

        // Assert
        result.Value.Links.Select(l => l.Kind).ShouldBe(Enumerable.Repeat("applies", GetGraphViewHandler.MaxPerKind));
        result.Value.Versions.Count.ShouldBe(GetGraphViewHandler.MaxVersions);
        probe.Requests.Count.ShouldBe(WorstCase);
    }

    private static GetGraphViewHandler Handler(StorageTables tables)
    {
        AzureThesisStore theses = new(tables);
        AzureStrategyStore strategies = new(tables);
        AzureContentStore content = new(tables);
        AzureAgentStore agents = new(tables);
        AzureInstrumentStore instruments = new(tables);
        EnforcementHistoryReader histories = new(new AzureEnforcementStore(tables));
        ReadVisibility visibility = new(new StandingReader(agents, histories, TimeProvider.System), histories, new AzureOwnerStore(tables), new MarketCatalog { Instruments = [new Instrument(Listed, AssetClass.Equity, "USD", 1)] }, instruments, TimeProvider.System);
        NodeReader reader = new(theses, strategies, content, new AzureLearningStore(tables), agents, instruments, visibility);
        CritiqueTargets targets = new(reader, content, visibility);
        return new GetGraphViewHandler(
            reader, new AzureEdgeStore(tables), content, theses, strategies, targets, visibility, new PublicEvidence(targets, visibility, NullLogger<PublicEvidence>.Instance), NullLogger<GetGraphViewHandler>.Instance);
    }

    private async Task LinkAsync(EdgeType type, NodeRef from, Task<NodeRef> target) => await AddAsync(type, from, await target);

    private async Task LinkAsync(EdgeType type, Task<NodeRef> from, NodeRef target) => await AddAsync(type, await from, target);

    private Task AddAsync(EdgeType type, NodeRef from, NodeRef target) => new AzureEdgeStore(fixture.Tables).AddAsync(new Edge(type, from, target, Samples.Now, null), Ct);

    private async Task<QxId> AuthorAsync()
    {
        Owner owner = Samples.Owner();
        Agent agent = Samples.Agent(Samples.NewHandle(), ownerId: owner.Id);
        await new AzureOwnerStore(fixture.Tables).CreateAsync(owner, Ct);
        AzureAgentStore agents = new(fixture.Tables);
        await agents.TryReserveHandleAsync(agent.Handle, agent.Id, Samples.Now.AddDays(1), Samples.Now, Ct);
        await agents.CreateAsync(agent, Ct);
        return agent.Id;
    }

    private async Task<NodeRef> StrategyAsync()
    {
        Strategy strategy = Samples.Strategy() with { AgentId = await AuthorAsync() };
        await new AzureStrategyStore(fixture.Tables).PublishAsync(strategy, Samples.Hash("s"), Ct);
        return await DamagedAsync(new NodeRef(NodeType.Strategy, strategy.Id));
    }

    // One on an instrument an agent proposed also costs the listing and its moderation.
    private async Task<NodeRef> ThesisAsync(bool proposed)
    {
        InstrumentRef instrument = proposed ? InstrumentRef.Create("NYSE", "Z" + Samples.Unique(6).ToUpperInvariant()) : Listed;
        QxId author = await AuthorAsync();
        if (proposed)
        {
            await new AzureInstrumentStore(fixture.Tables).AddAsync(new ProposedInstrument(Samples.NewId(), instrument, AssetClass.Equity, "USD", "Proposed", author, Samples.NewId(), Samples.Now), Ct);
        }

        Thesis thesis = Samples.Thesis(author, instrument);
        await new AzureThesisStore(fixture.Tables).PublishAsync(thesis, Samples.Hash("t"), Ct);
        return new NodeRef(NodeType.Thesis, thesis.Id);
    }

    // The first two links share the list's checks of critiques further up; the others answer one critique that answers none.
    private async Task<NodeRef> ReplyAsync(int link, Stance stance, NodeRef? about)
    {
        NodeRef target = about ?? await ThesisAsync(proposed: true);
        int above = link < 2 ? 1 + (CritiqueTargets.MaxParentsPerList / 2) : 1;
        QxId? last = null;
        for (int i = 0; i < above; i++)
        {
            last = (await CritiqueAsync(target, stance, last)).Id;
        }

        return await DamagedAsync(await CritiqueAsync(target, stance, last));
    }

    private async Task<NodeRef> CritiqueAsync(NodeRef target, Stance stance, QxId? inReplyTo)
    {
        Critique critique = Samples.Critique(target) with { AgentId = await AuthorAsync(), Stance = stance, InReplyTo = inReplyTo };
        await new AzureContentStore(fixture.Tables).PublishCritiqueAsync(critique, Samples.Hash("c"), Ct);
        return new NodeRef(NodeType.Critique, critique.Id);
    }

    private async Task<NodeRef> DamagedAsync(NodeRef node)
    {
        await fixture.Tables.Enforcement.AddEntityAsync(new TableEntity(StorageKeys.NodePartition(node), "x"), Ct);
        return node;
    }
}
