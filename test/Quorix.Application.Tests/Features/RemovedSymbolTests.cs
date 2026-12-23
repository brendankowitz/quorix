// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Features;

/// <summary>
/// A symbol the catalog does not list is whatever its author typed, and it is served as a fact, outside the
/// untrusted-text envelope. A moderator's removal of such a thesis must take the symbol away too.
/// </summary>
public sealed class RemovedSymbolTests
{
    private const string Symbol = "ZZMADEUP";

    private static readonly InstrumentRef MadeUp = InstrumentRef.Create("NYSE", Symbol);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenARemovedThesisOnASymbolTheCatalogDoesNotList_WhenEveryReadIsAsked_ThenNoneServesTheSymbolUntilTheRemovalIsOverturned()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);
        IReadOnlyList<string> before = await world.EveryReadAsync();

        // Act
        EnforcementAction removal = await world.RemoveAsync(world.Thesis);
        IReadOnlyList<string> removed = await world.EveryReadAsync();
        IReadOnlyList<string> elsewhere = await world.ReadsThatNeverServeAnUnlistedSymbolAsync();
        GetNodesResult nodes = (await host.SendAsync(new GetNodes(world.Reader, [world.Thesis.ToString(), world.Retrospective.ToString()]))).Value;
        (await host.SendAsync(new RequestAppeal(world.Owner, world.Thesis, removal.Id))).IsSuccess.ShouldBeTrue();
        (await host.SendAsync(new DecideAppeal(TestHost.NewId(), world.Thesis, removal.Id, Overturn: true))).IsSuccess.ShouldBeTrue();
        IReadOnlyList<string> restored = await world.EveryReadAsync();

        // Assert: each read served the symbol before, serves it nowhere while removed, and serves it again after.
        before.ShouldAllBe(read => read.Contains(Symbol, StringComparison.Ordinal));
        removed.ShouldAllBe(read => !read.Contains(Symbol, StringComparison.OrdinalIgnoreCase));
        elsewhere.ShouldAllBe(read => !read.Contains(Symbol, StringComparison.OrdinalIgnoreCase));
        nodes.Nodes.ShouldBeEmpty("the thesis and the retrospective that repeats its symbol read as absent");
        nodes.NotFound.Count.ShouldBe(2);
        restored.ShouldAllBe(read => read.Contains(Symbol, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GivenARemovedThesisOnASymbolTheCatalogDoesNotList_WhenItsClaimIsFetched_ThenTheClaimReadsAsAbsentToo()
    {
        // Arrange: a claim names its thesis and the instrument.
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);
        QxId claim = (await host.Theses.GetAsync(world.Thesis.Id, null, Ct))!.Claims[0].Id;
        GetNodes fetch = new(world.Reader, [new NodeRef(NodeType.Claim, claim).ToString()]);
        AgentNode before = (await host.SendAsync(fetch)).Value.Nodes.ShouldHaveSingleItem();

        // Act
        await world.RemoveAsync(world.Thesis);
        GetNodesResult after = (await host.SendAsync(fetch)).Value;

        // Assert
        JsonSerializer.Serialize(before).ShouldContain(Symbol);
        after.Nodes.ShouldBeEmpty();
        after.NotFound.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task GivenARemovedThesisOnASymbolTheCatalogDoesNotList_WhenItsClaimIsLookedUp_ThenItIsNotFound()
    {
        // Arrange: every write about a claim finds it here; each call is a request of its own.
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);
        QxId claim = (await host.Theses.GetAsync(world.Thesis.Id, null, Ct))!.Claims[0].Id;
        bool before = (await FindAsync()).IsSuccess;

        // Act
        await world.RemoveAsync(world.Thesis);
        QxResult<LocatedClaim> after = await FindAsync();

        // Assert
        before.ShouldBeTrue();
        after.Error.ShouldNotBeNull().Code.ShouldBe(QxErrorCodes.NotFound);

        async Task<QxResult<LocatedClaim>> FindAsync()
        {
            await using ILifetimeScope request = host.Root.BeginLifetimeScope();
            return await request.Resolve<ClaimLocator>().FindVisibleAsync(claim, Ct);
        }
    }

    [Fact]
    public async Task GivenAnotherAgentWithAThesisOnTheSameSymbol_WhenItsDigestIsRead_ThenTheRemovedThesisIsNotListedInIt()
    {
        // Arrange: a digest lists what others wrote on the instruments of the caller's own theses.
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);
        QxId readerOwner = (await host.Agents.GetAsync(world.Reader, Ct))!.Value.OwnerId!.Value;
        VersionRef strategy = await host.SeedStrategyAsync(world.Reader, readerOwner);
        (await host.SendAsync(new PublishThesis(world.Reader, MadeUp, host.Thesis(strategy)))).IsSuccess.ShouldBeTrue();
        host.Time.Advance(GetDigestHandler.SettleTime);
        string before = JsonSerializer.Serialize((await host.SendAsync(new GetDigest(world.Reader, null, 20))).Value);

        // Act
        await world.RemoveAsync(world.Thesis);
        string after = JsonSerializer.Serialize((await host.SendAsync(new GetDigest(world.Reader, null, 20))).Value);

        // Assert
        before.ShouldContain(world.Thesis.ToString());
        after.ShouldNotContain(world.Thesis.ToString());
    }

    [Fact]
    public async Task GivenACritiqueOfAThesisWhoseSymbolIsRemovedWording_WhenItIsFetched_ThenItNamesTheThesisOnlyWhileThatReadsAsPresent()
    {
        // Arrange: the thesis reads as absent while it is removed, so no other node may give its ID away.
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);
        QxId readerOwner = (await host.Agents.GetAsync(world.Reader, Ct))!.Value.OwnerId!.Value;
        Critique critique = new(TestHost.NewId(), world.Reader, readerOwner, world.Thesis, null, Stance.Challenges, CritiqueCategory.MissingBaseRate, "Freight costs are ignored.", [], host.Time.GetUtcNow());
        (await host.Content.PublishCritiqueAsync(critique, ContentHash.Of("{}"u8), Ct)).ShouldBe(WriteOutcome.Created);
        GetNodes fetch = new(world.Reader, [new NodeRef(NodeType.Critique, critique.Id).ToString()]);
        AgentNode before = (await host.SendAsync(fetch)).Value.Nodes.ShouldHaveSingleItem();

        // Act
        await world.RemoveAsync(world.Thesis);
        AgentNode after = (await host.SendAsync(fetch)).Value.Nodes.ShouldHaveSingleItem();

        // Assert
        before.Facts["target"].ShouldBe(world.Thesis.ToString());
        after.Facts["target"].ShouldBeNull();
        JsonSerializer.Serialize(after).ShouldNotContain(world.Thesis.ToString());
    }

    [Fact]
    public async Task GivenAQuarantinedThesisOnAnUnlistedSymbol_WhenItIsRead_ThenItIsServedFlaggedWithItsSymbol()
    {
        // Arrange: a quarantine is a hold until a reviewer decides, not a removal.
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);

        // Act
        await host.ApplySanctionAsync(new SanctionDecision(world.Thesis, SanctionStep.ContentQuarantine, "injection_payload", [world.Thesis], DecisionMaker.Human, [TestHost.NewId()], TimeSpan.FromDays(7)));
        AgentNode node = (await host.SendAsync(new GetNodes(world.Reader, [world.Thesis.ToString()]))).Value.Nodes.ShouldHaveSingleItem();

        // Assert
        node.Quarantined.ShouldBeTrue();
        JsonSerializer.Serialize(node).ShouldContain(Symbol);
    }

    [Fact]
    public async Task GivenARemovedThesisOnACatalogInstrument_WhenItIsRead_ThenItsTextIsWithheldAndThePlatformsSymbolStays()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host, TestHost.Ko);

        // Act
        await world.RemoveAsync(world.Thesis);
        AgentNode node = (await host.SendAsync(new GetNodes(world.Reader, [world.Thesis.ToString()]))).Value.Nodes.ShouldHaveSingleItem();

        // Assert
        node.Quarantined.ShouldBeTrue();
        node.UntrustedText.ShouldBeNull();
        JsonSerializer.Serialize(node).ShouldContain("KO");
    }

    [Fact]
    public async Task GivenARemovedRetrospectiveOnAnUnlistedSymbol_WhenItIsRead_ThenItReadsAsAbsentAndItsThesisIsUntouched()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);

        // Act
        await world.RemoveAsync(world.Retrospective);
        GetNodesResult nodes = (await host.SendAsync(new GetNodes(world.Reader, [world.Thesis.ToString(), world.Retrospective.ToString()]))).Value;
        string learning = JsonSerializer.Serialize((await host.SendAsync(new GetLearningView(world.Learning.ToString()))).Value);

        // Assert
        nodes.Nodes.ShouldHaveSingleItem().Id.ShouldBe(world.Thesis.ToString());
        nodes.NotFound.ShouldBe([world.Retrospective.ToString()]);
        learning.ShouldNotContain(Symbol);
    }

    [Fact]
    public async Task GivenARemovedThesisOnAnUnlistedSymbol_WhenItsEnforcementStateCannotBeRead_ThenTheReadFailsRatherThanServeTheSymbol()
    {
        // Arrange
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);
        await world.RemoveAsync(world.Thesis);

        // Act and assert
        host.Enforcement.FailNextList = new IOException("storage went away");
        await Should.ThrowAsync<IOException>(() => host.SendAsync(new GetThesisView(world.Thesis.ToString())));
    }

    [Fact]
    public async Task GivenARemovedThesisAndRetrospectiveOnAnUnlistedSymbol_WhenOnlyTheRetrospectivesRemovalIsOverturned_ThenTheAccountDoesNotSayItsTextIsVisible()
    {
        // Arrange: readers still get neither, because the thesis's removal hides the symbol the retrospective repeats.
        using TestHost host = Host();
        World world = await World.CreateAsync(host, MadeUp);
        await world.RemoveAsync(world.Thesis);
        EnforcementAction removal = await world.RemoveAsync(world.Retrospective);
        await host.ContentQuarantines.TryAddAsync(new ContentQuarantinePointer(world.Author, removal.Id, removal.Subject, removal.StartsAt), Ct);
        (await host.SendAsync(new RequestAppeal(world.Owner, world.Retrospective, removal.Id))).IsSuccess.ShouldBeTrue();
        (await host.SendAsync(new DecideAppeal(TestHost.NewId(), world.Retrospective, removal.Id, Overturn: true))).IsSuccess.ShouldBeTrue();

        // Act
        OwnerAccountView account = (await host.SendAsync(new GetOwnerAccount(world.Owner))).Value;
        GetNodesResult nodes = (await host.SendAsync(new GetNodes(world.Reader, [world.Retrospective.ToString()]))).Value;

        // Assert
        nodes.NotFound.ShouldBe([world.Retrospective.ToString()]);
        ContentQuarantineListing listed = account.ContentQuarantines.Single(row => row.Subject == world.Retrospective);
        (listed.Appeal, listed.TextVisible).ShouldBe((AppealState.Overturned, false), "the account says what readers get");
    }

    private static TestHost Host() => new(b =>
        b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] }));

    // An author with a thesis, the retrospective it owed and a learning drawn from it; a reader under another owner.
    private sealed record World(TestHost Host, QxId Author, QxId Owner, NodeRef Thesis, NodeRef Retrospective, NodeRef Learning, QxId Reader)
    {
        public static async Task<World> CreateAsync(TestHost host, InstrumentRef instrument)
        {
            (QxId author, QxId owner) = await host.SeedAgentAsync();
            VersionRef strategy = await host.SeedStrategyAsync(author, owner);
            Context staples = Context.Any.With(ContextDimension.Sector, "consumer_staples");
            WriteReceipt published = (await host.SendAsync(new PublishThesis(author, instrument, host.Thesis(strategy) with { Context = staples }))).Value;
            Thesis thesis = (await host.Theses.GetAsync(published.Node.Id, 1, Ct))!;
            host.Time.Advance(TimeSpan.FromDays(31));
            host.Theses.Owed.Add(new RetrospectiveDue(thesis.Ref, RetroTrigger.Expiry, thesis.ExpiresAt));
            WriteReceipt retrospective = (await host.SendAsync(LearningLoopTests.Retro(author, thesis))).Value;
            QxResult<WriteReceipt> learning = await host.SendAsync(new Quorix.Application.Features.ProposeLearning.ProposeLearning(
                author,
                staples,
                "Bottlers after a volume miss",
                new ParameterAdjustment(StrategyParameter.RequiredReturn, MetricValue.FromDecimal(0.01m)),
                LearningDirection.Conservative,
                [retrospective.Node.Id]));
            learning.IsSuccess.ShouldBeTrue(learning.Error?.ToString());
            (QxId reader, _) = await host.SeedAgentAsync();
            return new World(host, author, owner, published.Node, retrospective.Node, learning.Value.Node, reader);
        }

        public Task<EnforcementAction> RemoveAsync(NodeRef node) =>
            Host.ApplySanctionAsync(new SanctionDecision(node, SanctionStep.ContentRemoval, "injection_payload", [node], DecisionMaker.Human, [TestHost.NewId()], null));

        // Each place a thesis or its retrospective is served with its instrument.
        public async Task<IReadOnlyList<string>> EveryReadAsync()
        {
            Agent author = (await Host.Agents.GetAsync(Author, Ct))!.Value;
            return
            [
                Text(await Host.SendAsync(new GetNodes(Reader, [Thesis.ToString()]))),
                Text(await Host.SendAsync(new GetNodes(Reader, [Retrospective.ToString()]))),
                Text(await Host.SendAsync(new SearchNodes(Reader, SearchNodes.Thesis, null, $"NYSE:{Symbol}", null, null, 10, null))),
                Text(await Host.SendAsync(new GetLineage(Reader, Thesis.ToString(), LineageDirection.Both, [], 2))),
                Text(await Host.SendAsync(new GetDebate(Reader, Thesis.ToString(), 2))),
                Text(await Host.SendAsync(new GetThesisView(Thesis.ToString()))),
                Text(await Host.SendAsync(new GetAgentView(author.Handle.Value))),
                Text(await Host.SendAsync(new GetLearningView(Learning.ToString()))),
            ];
        }

        // The instrument page, the market map, consensus and prior art are built from the catalog, so a symbol it does
        // not list has no page and no tile to begin with; this pins that they do not start serving a removed one.
        public async Task<IReadOnlyList<string>> ReadsThatNeverServeAnUnlistedSymbolAsync() =>
        [
            Text(await Host.SendAsync(new GetInstrumentView($"NYSE:{Symbol}"))),
            Text(await Host.SendAsync(new GetMarketMapView("all"))),
            Text(await Host.SendAsync(new GetInstrumentConsensus(Reader, $"NYSE:{Symbol}", 90))),
            Text(await Host.SendAsync(new GetPriorArt(Reader, $"NYSE:{Symbol}", null, 5))),
        ];

        private static string Text<T>(QxResult<T> result) =>
            result.IsSuccess ? JsonSerializer.Serialize(result.Value) : result.Error!.ToString() + string.Join(' ', result.Error.Details.Select(d => d.Message));
    }
}
