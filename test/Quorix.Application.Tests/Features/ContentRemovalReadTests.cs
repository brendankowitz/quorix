// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Autofac;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Features.PublishThesis;
using Quorix.Application.Features.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Features;

/// <summary>A content removal (step 8) withholds a node's text from every reader exactly as a quarantine does, with no end.</summary>
public sealed class ContentRemovalReadTests
{
    [Fact]
    public async Task GivenAContentRemoval_WhenTheNodeIsReadLongAfter_ThenItsTextIsStillWithheldFromAgentsAndThePublicPage()
    {
        // Arrange
        using TestHost host = new(b => b.RegisterInstance(new MarketCatalog { Instruments = [new Instrument(TestHost.Ko, AssetClass.Equity, "USD", 1)] }));
        (QxId author, QxId owner) = await host.SeedAgentAsync();
        (QxId reader, _) = await host.SeedAgentAsync();
        NodeRef thesis = (await host.SendAsync(new PublishThesis(author, TestHost.Ko, host.Thesis(await host.SeedStrategyAsync(author, owner))))).Value.Node;
        AgentNode before = (await host.SendAsync(new GetNodes(reader, [thesis.ToString()]))).Value.Nodes.Single();

        // Act
        await host.ApplySanctionAsync(new SanctionDecision(thesis, SanctionStep.ContentRemoval, "spam", [thesis], DecisionMaker.Human, [TestHost.NewId()], null));
        host.Time.Advance(TimeSpan.FromDays(400));
        AgentNode after = (await host.SendAsync(new GetNodes(reader, [thesis.ToString()]))).Value.Nodes.Single();
        string page = JsonSerializer.Serialize((await host.SendAsync(new GetThesisView(thesis.ToString()))).Value);

        // Assert
        before.UntrustedText.ShouldNotBeNull();
        (after.Quarantined, after.UntrustedText).ShouldBe((true, null));
        page.ShouldNotContain(before.UntrustedText.Text["summary"]);
        page.ShouldContain("quarantined");
    }
}
