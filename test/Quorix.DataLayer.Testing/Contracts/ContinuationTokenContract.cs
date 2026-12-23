// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing.Contracts;

/// <summary>
/// Every paged list binds its continuation token to the list it came from: a token from another
/// partition or another list is rejected with <see cref="ArgumentException"/>, never used to start the
/// scan somewhere else, and the token still reads the next page of its own list.
/// </summary>
public abstract class ContinuationTokenContract(IStorageFactory factory) : StorageContract(factory)
{
    [Fact]
    public async Task GivenEnforcementTokenFromAnotherSubject_WhenListed_ThenItIsRejected()
    {
        NodeRef a = new(NodeType.Agent, Samples.NewId());
        NodeRef b = new(NodeType.Agent, Samples.NewId());
        foreach (NodeRef subject in new[] { a, a, b, b })
        {
            await Storage.Enforcement.AppendAsync(Samples.Enforcement(subject), Ct);
        }

        await AssertBoundAsync(
            t => Storage.Enforcement.ListAsync(a, 1, t, Ct),
            t => Storage.Enforcement.ListAsync(b, 1, t, Ct));
    }

    [Fact]
    public async Task GivenEndorsementTokenFromAnotherTarget_WhenListed_ThenItIsRejected()
    {
        NodeRef a = new(NodeType.Thesis, Samples.NewId());
        NodeRef b = new(NodeType.Thesis, Samples.NewId());
        foreach (NodeRef target in new[] { a, a, b, b })
        {
            await Storage.Endorsements.TryAddAsync(Samples.Endorsement(target), Ct);
        }

        await AssertBoundAsync(
            t => Storage.Endorsements.ListAsync(a, 1, t, Ct),
            t => Storage.Endorsements.ListAsync(b, 1, t, Ct));
    }

    [Fact]
    public async Task GivenVoteTokenFromAnotherContext_WhenListed_ThenItIsRejected()
    {
        NodeRef target = new(NodeType.Strategy, Samples.NewId());
        Context a = Samples.ContextWith(Samples.NewTag());
        Context b = Samples.ContextWith(Samples.NewTag());
        foreach (Context context in new[] { a, a, b, b })
        {
            await Storage.Votes.TryInsertAsync(Samples.Vote(target, context, Samples.NewId()), Ct);
        }

        await AssertBoundAsync(
            t => Storage.Votes.ListAsync(target, a.Hash, 1, t, Ct),
            t => Storage.Votes.ListAsync(target, b.Hash, 1, t, Ct));
    }

    [Fact]
    public async Task GivenEdgeTokenFromAnotherNodeOrDirection_WhenListed_ThenItIsRejected()
    {
        NodeRef a = new(NodeType.Strategy, Samples.NewId());
        NodeRef b = new(NodeType.Strategy, Samples.NewId());
        foreach (NodeRef from in new[] { a, a, b, b })
        {
            await Storage.Edges.AddAsync(new Edge(EdgeType.Cites, from, new NodeRef(NodeType.Thesis, Samples.NewId()), Samples.Now, null), Ct);
        }

        await AssertBoundAsync(
            t => Storage.Edges.ListOutgoingAsync(a, null, 1, t, Ct),
            t => Storage.Edges.ListOutgoingAsync(b, null, 1, t, Ct));
        await AssertBoundAsync(
            t => Storage.Edges.ListOutgoingAsync(a, null, 1, t, Ct),
            t => Storage.Edges.ListOutgoingAsync(a, EdgeType.Cites, 1, t, Ct));
    }

    [Fact]
    public async Task GivenDueTokenFromAnotherBoundOrMarket_WhenListed_ThenItIsRejected()
    {
        string market = Samples.NewMarket();
        string other = Samples.NewMarket();
        DateOnly day = new(2026, 6, 1);
        foreach (DateOnly date in new[] { day, day, day.AddDays(1), day.AddDays(1) })
        {
            await Storage.Due.AddAsync(new DueClaim(market, date, Samples.NewId(), new VersionRef(Samples.NewId(), 1)), Ct);
            await Storage.Due.AddAsync(new DueClaim(other, date, Samples.NewId(), new VersionRef(Samples.NewId(), 1)), Ct);
        }

        await AssertBoundAsync(
            t => Storage.Due.ListAsync(market, day.AddDays(1), 1, t, Ct),
            t => Storage.Due.ListAsync(market, day.AddDays(2), 1, t, Ct));
        await AssertBoundAsync(
            t => Storage.Due.ListAsync(market, day.AddDays(2), 1, t, Ct),
            t => Storage.Due.ListAsync(other, day.AddDays(2), 1, t, Ct));
    }

    [Fact]
    public async Task GivenReportTokenFromAnotherTarget_WhenListed_ThenItIsRejected()
    {
        NodeRef a = new(NodeType.Thesis, Samples.NewId());
        NodeRef b = new(NodeType.Thesis, Samples.NewId());
        foreach (NodeRef target in new[] { a, a, b, b })
        {
            await Storage.Reports.AddAsync(new ContentReport(Samples.NewId(), target, Samples.NewId(), Samples.NewId(), ReportReason.Spam, null, Samples.Now), Ct);
        }

        await AssertBoundAsync(
            t => Storage.Reports.ListAsync(a, 1, t, Ct),
            t => Storage.Reports.ListAsync(b, 1, t, Ct));
    }

    [Fact]
    public async Task GivenCritiqueTokenFromAnotherTarget_WhenListed_ThenItIsRejected()
    {
        NodeRef a = new(NodeType.Thesis, Samples.NewId());
        NodeRef b = new(NodeType.Thesis, Samples.NewId());
        foreach (NodeRef target in new[] { a, a, b, b })
        {
            Critique critique = Samples.Critique(target);
            await Storage.Content.PublishCritiqueAsync(critique, Samples.Hash(critique.Id.ToString()), Ct);
        }

        await AssertBoundAsync(
            t => Storage.Content.ListCritiquesAsync(a, 1, t, Ct),
            t => Storage.Content.ListCritiquesAsync(b, 1, t, Ct));
    }

    [Fact]
    public async Task GivenThesisTokenFromAnotherAgent_WhenListed_ThenItIsRejected()
    {
        QxId a = Samples.NewId();
        QxId b = Samples.NewId();
        foreach (QxId agent in new[] { a, a, b, b })
        {
            Thesis thesis = Samples.Thesis(agent);
            await Storage.Theses.PublishAsync(thesis, Samples.Hash(thesis.Id.ToString()), Ct);
        }

        await AssertBoundAsync(
            t => Storage.Theses.ListByAgentAsync(a, 1, t, Ct),
            t => Storage.Theses.ListByAgentAsync(b, 1, t, Ct));
    }

    [Fact]
    public async Task GivenAttestationTokenFromAnotherClaimAgentOrList_WhenListed_ThenItIsRejected()
    {
        QxId a = Samples.NewId();
        QxId b = Samples.NewId();
        AttestedReport report = new(AttestationStance.Confirm, null, true, Samples.Now, null, null, AttestationSourceKind.Other, "source", Samples.Now);
        foreach (QxId id in new[] { a, a, b, b })
        {
            // Each is both a claim with two reports and an agent with two claims.
            await Storage.Attestations.TryAddAsync(new Attestation(id, new VersionRef(Samples.NewId(), 1), Samples.NewId(), Samples.NewId(), report, Samples.Now, "salt"), true, 0, Ct);
            await Storage.Attestations.IndexAsync(id, Samples.NewId(), Samples.Now, Ct);
        }

        await AssertBoundAsync(
            t => Storage.Attestations.ListAsync(a, 1, t, Ct),
            t => Storage.Attestations.ListAsync(b, 1, t, Ct));
        await AssertBoundAsync(
            t => Storage.Attestations.ListByAgentAsync(a, 1, t, Ct),
            t => Storage.Attestations.ListByAgentAsync(b, 1, t, Ct));
        string other = (await Storage.Attestations.ListByAgentAsync(a, 1, null, Ct)).ContinuationToken.ShouldNotBeNull();
        await Should.ThrowAsync<ArgumentException>(() => Storage.Attestations.ListAsync(a, 1, other, Ct));
    }

    private static async Task AssertBoundAsync<T>(Func<string?, Task<Page<T>>> own, Func<string?, Task<Page<T>>> foreign)
    {
        // Arrange
        Page<T> first = await own(null);
        string token = first.ContinuationToken.ShouldNotBeNull();

        // Act
        Page<T> next = await own(token);

        // Assert
        next.Items.ShouldNotBeEmpty();
        await Should.ThrowAsync<ArgumentException>(() => foreign(token));
        await Should.ThrowAsync<ArgumentException>(() => own("not-a-token"));
    }
}
