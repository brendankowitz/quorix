// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Views;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests;

/// <summary>The public enforcement ledger over HTTP: its shape, validators, cursors and OpenAPI.</summary>
public sealed class EnforcementListEndpointTests
{
    private static readonly Uri Ledger = new("/v1/views/enforcement", UriKind.Relative);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenBansOfAClosedWeek_WhenTheLedgerIsRead_ThenItHasTheContractsFieldsAndNoIdentifier()
    {
        // Arrange
        using ApiFactory factory = new();
        IReadOnlyList<EnforcementListEntry> rows = await SeedAsync(factory, 1);
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage response = await client.GetAsync(Ledger, Ct);
        string body = await response.Content.ReadAsStringAsync(Ct);
        using HttpResponseMessage unchanged = await RevalidateAsync(client, response);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        JsonNode view = JsonNode.Parse(body)!;
        ViewContractTests.Check(view, typeof(EnforcementView)).ShouldBeEmpty();
        JsonObject item = view["items"]!.AsArray().ShouldHaveSingleItem()!.AsObject();
        item.Select(p => p.Key).ShouldBe(["weekOf", "withheld", "step", "reasonCode", "duration", "decidedBy"]);
        view["appeals"]!.AsArray().ShouldBeEmpty("one owner is too few");
        ((bool)item["withheld"]!).ShouldBeTrue();
        item["step"].ShouldBeNull();
        EnforcementListEntry row = rows.Single();
        foreach (QxId id in new[] { row.ListingId, row.ActionId, row.Subject.Id, row.OwnerId!.Value })
        {
            body.ShouldNotContain(id.ToString());
        }

        response.Headers.ETag!.IsWeak.ShouldBeFalse("the last page has no sealed cursor");
        response.Headers.CacheControl!.ToString().ShouldBe("public, no-cache");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
    }

    [Fact]
    public async Task GivenMoreThanOnePage_WhenTheLedgerIsReadAndProbed_ThenTheETagIsWeakAndStableAndTheCursorContinues()
    {
        // Arrange
        using ApiFactory factory = new();
        await SeedAsync(factory, 21);
        using HttpClient client = factory.Client();

        // Act
        using HttpResponseMessage first = await client.GetAsync(Ledger, Ct);
        JsonObject body = await TestAgent.Json(first);
        using HttpResponseMessage unchanged = await RevalidateAsync(client, first);
        using HttpResponseMessage head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, Ledger), Ct);
        JsonObject last = await TestAgent.Json(await client.GetAsync(new Uri("/v1/views/enforcement?cursor=" + Uri.EscapeDataString((string)body["nextCursor"]!), UriKind.Relative), Ct));
        JsonObject document = await TestAgent.Json(await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct));

        // Assert
        body["items"]!.AsArray().Count.ShouldBe(20);
        first.Headers.ETag!.IsWeak.ShouldBeTrue("the sealed cursor differs on every request");
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        head.Headers.ETag.ShouldBe(first.Headers.ETag);
        last["items"]!.AsArray().Count.ShouldBe(1);
        last["nextCursor"].ShouldBeNull();
        document["paths"]!.AsObject().ShouldContainKey("/v1/views/enforcement");
    }

    [Fact]
    public async Task GivenACursorOfAnotherList_WhenTheLedgerIsRead_ThenItIs410()
    {
        using ApiFactory factory = new();
        using HttpClient client = factory.Client();

        using HttpResponseMessage refused = await client.GetAsync(new Uri("/v1/views/enforcement?cursor=nope", UriKind.Relative), Ct);

        refused.StatusCode.ShouldBe(HttpStatusCode.Gone);
        ((string)(await TestAgent.Json(refused))["code"]!).ShouldBe("cursor_expired");
    }

    private static async Task<HttpResponseMessage> RevalidateAsync(HttpClient client, HttpResponseMessage earlier)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Ledger);
        request.Headers.IfNoneMatch.Add(earlier.Headers.ETag!);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<IReadOnlyList<EnforcementListEntry>> SeedAsync(ApiFactory factory, int count)
    {
        IEnforcementStore enforcement = factory.Services.GetRequiredService<IEnforcementStore>();
        IEnforcementListStore list = factory.Services.GetRequiredService<IEnforcementListStore>();
        DateTimeOffset at = factory.Clock.GetUtcNow();
        List<EnforcementListEntry> rows = [];
        for (int i = 0; i < count; i++)
        {
            NodeRef subject = new(NodeType.Agent, QxId.Create(at, 1, i));
            EnforcementAction ban = new(QxId.Create(at, 2, i), subject, SanctionStep.AgentBan, "fund_extraction", [subject], DecisionMaker.Human, [QxId.Create(at, 3, i)], at, null, AppealState.None, null);
            EnforcementListEntry row = new(QxId.Create(at, 4, i), 0, ban.Id, subject, ban.Step, QxId.Create(at, 5, i), at);
            (await list.TryAddAsync(row, Ct)).ShouldBe(WriteOutcome.Created);
            (await enforcement.AppendAsync(ban, Ct)).ShouldBe(WriteOutcome.Created);
            rows.Add(row);
        }

        // The factory starts at the real time, so the week may be at any point: go on until the ledger has closed it.
        factory.Clock.SetUtcNow(EnforcementListOrder.WeekOf(at).AddDays(7) + GetEnforcementViewHandler.SettleTime);
        return rows;
    }
}
