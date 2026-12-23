// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>The <see cref="Domain.Storage.IInstrumentStore"/> contract. Tests share a store, so each uses a market of its own.</summary>
public abstract class InstrumentStoreContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenAProposal_WhenAddedAndDeliveredAgain_ThenItIsStoredOnceAndReadByKeyAndById()
    {
        // Arrange
        ProposedInstrument proposed = Proposal(NewMarket(), "BRK.B");

        // Act
        ProposedInstrument first = await Storage.Instruments.AddAsync(proposed, Ct);
        ProposedInstrument again = await Storage.Instruments.AddAsync(proposed with { }, Ct);

        // Assert
        first.ShouldBe(proposed);
        again.ShouldBe(proposed);
        (await Storage.Instruments.GetAsync(proposed.Ref, Ct)).ShouldBe(proposed);
        (await Storage.Instruments.GetByIdAsync(proposed.Id, Ct)).ShouldBe(proposed);
        (await Storage.Instruments.ListAsync(proposed.Ref.Market, null, 10, Ct)).ShouldBe([proposed]);
    }

    [Fact]
    public async Task GivenAListedInstrument_WhenAnotherAgentAddsIt_ThenTheFirstStandsAndTheSecondIdIsAbsent()
    {
        // Arrange
        string market = NewMarket();
        ProposedInstrument first = await Storage.Instruments.AddAsync(Proposal(market, "BHP"), Ct);
        ProposedInstrument second = Proposal(market, "BHP") with { ProposedName = "Another name", Currency = "USD" };

        // Act
        ProposedInstrument stored = await Storage.Instruments.AddAsync(second, Ct);

        // Assert
        stored.ShouldBe(first);
        (await Storage.Instruments.GetAsync(first.Ref, Ct)).ShouldBe(first);
        (await Storage.Instruments.GetByIdAsync(second.Id, Ct)).ShouldBeNull();
        (await Storage.Instruments.GetByProposalAsync(second.Id, Ct)).ShouldBe(first, "the lost proposal still leads to the listing that won");
        (await Storage.Instruments.GetByProposalAsync(first.Id, Ct)).ShouldBe(first);
    }

    [Fact]
    public async Task GivenManyAgentsAtOnce_WhenTheyAddOneInstrument_ThenAllAreAnsweredWithTheSameListing()
    {
        // Arrange
        string market = NewMarket();
        ProposedInstrument[] rivals = [.. Enumerable.Range(0, 8).Select(_ => Proposal(market, "BHP"))];

        // Act
        ProposedInstrument[] answers = await Task.WhenAll(rivals.Select(r => Task.Run(() => Storage.Instruments.AddAsync(r, Ct), Ct)));

        // Assert
        ProposedInstrument winner = answers.Distinct().ShouldHaveSingleItem();
        rivals.ShouldContain(winner);
        foreach (ProposedInstrument rival in rivals)
        {
            (await Storage.Instruments.GetByIdAsync(rival.Id, Ct)).ShouldBe(rival == winner ? winner : null);
        }
    }

    [Fact]
    public async Task GivenAMarket_WhenListedPageByPage_ThenSymbolsComeInOrdinalOrderWithNoneRepeatedOrMissed()
    {
        // Arrange: B, B&B, B.A and B1 are neighbours, so a page boundary between them shows a skipped or repeated key.
        string market = NewMarket();
        string[] symbols = ["ZZZ", "B1", "B", "7203", "B.A", "AAA", "B&B"];
        foreach (string symbol in symbols)
        {
            await Storage.Instruments.AddAsync(Proposal(market, symbol), Ct);
        }

        await Storage.Instruments.AddAsync(Proposal(NewMarket(), "OTHER"), Ct);

        // Act
        List<string> listed = [];
        string? after = null;
        while (await Storage.Instruments.ListAsync(market, after, 1, Ct) is [ProposedInstrument next])
        {
            listed.Add(next.Ref.Symbol);
            after = next.Ref.Symbol;
        }

        // Assert
        listed.ShouldBe(["7203", "AAA", "B", "B&B", "B.A", "B1", "ZZZ"]);
        (await Storage.Instruments.ListAsync(market, "B", 2, Ct)).Select(i => i.Ref.Symbol).ShouldBe(["B&B", "B.A"]);
        (await Storage.Instruments.ListAsync(market, "BB", 10, Ct)).Select(i => i.Ref.Symbol).ShouldBe(["ZZZ"]);
    }

    [Fact]
    public async Task GivenSymbolsWithASlash_WhenListedFromAnySymbol_ThenTheOrderIsOrdinal()
    {
        // Arrange: only FX writes a slash; the prefix keeps other tests' listings apart.
        string prefix = NewMarket();
        string[] ordered = [$"{prefix}&B", $"{prefix}/B", $"{prefix}/B&C", $"{prefix}/B/C", $"{prefix}/B0", $"{prefix}0", $"{prefix}A"];
        foreach (string symbol in ordered.Reverse())
        {
            await Storage.Instruments.AddAsync(Proposal("FX", symbol), Ct);
        }

        // Act and assert
        for (int i = 0; i < ordered.Length; i++)
        {
            string after = i == 0 ? prefix : ordered[i - 1];
            (await Storage.Instruments.ListAsync("FX", after, ordered.Length - i, Ct)).Select(p => p.Ref.Symbol).ShouldBe(ordered[i..], after);
        }
    }

    [Fact]
    public async Task GivenListingsOnSeveralMarkets_WhenAllAreListed_ThenEachIsThereOnceAndNoLostProposal()
    {
        // Arrange
        ProposedInstrument[] added = [Proposal(NewMarket(), "AAA"), Proposal(NewMarket(), "AAA"), Proposal("FX", $"{NewMarket()}/B")];
        foreach (ProposedInstrument proposal in added)
        {
            await Storage.Instruments.AddAsync(proposal, Ct);
        }

        ProposedInstrument lost = Proposal(added[0].Ref);
        await Storage.Instruments.AddAsync(lost, Ct);

        // Act: other tests' listings may be there too.
        IReadOnlyList<ProposedInstrument> all = await Storage.Instruments.ListAllAsync(Ct);

        // Assert
        all.Where(i => added.Any(a => a.Ref == i.Ref)).ShouldBe(added, ignoreOrder: true);
        all.ShouldNotContain(i => i.Id == lost.Id);
    }

    [Fact]
    public async Task GivenNothingListed_WhenRead_ThenItIsAbsent()
    {
        (await Storage.Instruments.GetAsync(InstrumentRef.Create(NewMarket(), "A/B"), Ct)).ShouldBeNull();
        (await Storage.Instruments.GetByIdAsync(Samples.NewId(), Ct)).ShouldBeNull();
        (await Storage.Instruments.GetByProposalAsync(Samples.NewId(), Ct)).ShouldBeNull();
        (await Storage.Instruments.ListAsync(NewMarket(), null, 10, Ct)).ShouldBeEmpty();
        await Should.ThrowAsync<ArgumentException>(() => Storage.Instruments.ListAsync("nyse", null, 10, Ct));
    }

    private static string NewMarket() => "M" + Samples.NewId();

    private static ProposedInstrument Proposal(string market, string symbol) => Proposal(InstrumentRef.Create(market, symbol));

    private static ProposedInstrument Proposal(InstrumentRef instrument) =>
        new(Samples.NewId(), instrument, AssetClass.Equity, "AUD", "BHP Group", Samples.NewId(), Samples.NewId(), Samples.Now);
}
