// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Azure.Data.Tables;
using Medino;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quorix.Application.Configuration;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Infrastructure;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// The moderation queue over the Azure adapter, whose position is a service token that holds the row key of the
/// last case of a page. The in-memory adapter's is tested with the handler's other tests.
/// </summary>
public sealed class AzureReportQueueCursorTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenAPageThatEndsOnTheModeratorsOwnCase_WhenTheyPage_ThenTheCursorSaysNothingAboutItAndOnlyTheirOwnCursorOpens()
    {
        // Arrange: tables of this test's own, so the open cases are exactly the two below.
        AzureStorageOptions options = new() { ConnectionString = fixture.ConnectionString, ResourcePrefix = "q" + Samples.Unique(10) };
        ContainerBuilder builder = new();
        builder.RegisterModule(new AzureStorageModule(options));
        builder.RegisterModule<ApplicationModule>();
        builder.RegisterInstance(new MarketCatalog());
        builder.RegisterInstance(new CursorProtector(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(CursorProtector.KeyLength),
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(CursorProtector.KeyLength)));
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>)).SingleInstance();
        await using IContainer container = builder.Build();
        await container.Resolve<AzureStorageInitializer>().InitializeAsync(Ct);
        try
        {
            (QxId ownerOne, NodeRef one) = await SeedAsync(container);
            (QxId ownerTwo, NodeRef two) = await SeedAsync(container);
            IReportCaseStore cases = container.Resolve<IReportCaseStore>();
            Page<ReportCase> firstPage = await cases.ListOpenAsync(1, null, Ct);
            string storePosition = firstPage.ContinuationToken.ShouldNotBeNull();
            NodeRef own = firstPage.Items.Single().Target;
            (QxId moderator, QxId otherModerator, NodeRef other) = own == one ? (ownerOne, ownerTwo, two) : (ownerTwo, ownerOne, one);

            // Act
            ReportCasePage first = (await SendAsync(container, new ListReportCases(moderator, 1, null))).Value;
            ReportCasePage second = (await SendAsync(container, new ListReportCases(moderator, 1, first.NextCursor))).Value;
            QxResult<ReportCasePage> foreign = await SendAsync(container, new ListReportCases(otherModerator, 1, first.NextCursor));
            QxResult<ReportCasePage> unsealed = await SendAsync(container, new ListReportCases(moderator, 1, storePosition));

            // Assert
            (first.Cases.Count, first.Unreadable).ShouldBe((0, 0));
            string cursor = first.NextCursor.ShouldNotBeNull();
            cursor.ShouldNotBe(storePosition);
            cursor.ShouldNotContain(own.ToString());
            cursor.ShouldNotContain(own.Id.ToString());
            second.Cases.ShouldHaveSingleItem().Case.Target.ShouldBe(other);
            second.NextCursor.ShouldBeNull();
            foreign.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("cursor");
            unsealed.Error!.Details.ShouldHaveSingleItem().Path.ShouldBe("cursor");
        }
        finally
        {
            TableServiceClient tables = container.Resolve<AzureStorageClients>().Tables;
            await foreach (Azure.Data.Tables.Models.TableItem table in tables.QueryAsync(cancellationToken: CancellationToken.None))
            {
                if (table.Name.StartsWith(options.ResourcePrefix, StringComparison.Ordinal))
                {
                    await tables.DeleteTableAsync(table.Name, CancellationToken.None);
                }
            }
        }
    }

    private static async Task<TResponse> SendAsync<TResponse>(IContainer container, IRequest<TResponse> request)
    {
        await using ILifetimeScope scope = container.BeginLifetimeScope();
        return await scope.Resolve<IMediator>().SendAsync(request, Ct);
    }

    // An owner, its agent, a thesis filed under that owner and an open case on the thesis with one stored report.
    private static async Task<(QxId Owner, NodeRef Thesis)> SeedAsync(IContainer container)
    {
        Owner owner = Samples.Owner() with { Id = Samples.NewId() };
        await container.Resolve<IOwnerStore>().CreateAsync(owner, Ct);
        Agent agent = Samples.Agent(Samples.NewHandle(), ownerId: owner.Id) with { ClaimedAt = Samples.Now };
        await container.Resolve<IAgentStore>().TryReserveHandleAsync(agent.Handle, agent.Id, Samples.Now.AddDays(7), Samples.Now, Ct);
        await container.Resolve<IAgentStore>().CreateAsync(agent, Ct);
        Thesis thesis = Samples.Thesis(agent.Id) with { OwnerId = owner.Id };
        await container.Resolve<IThesisStore>().PublishAsync(thesis, Samples.Hash("t"), Ct);
        NodeRef target = new(NodeType.Thesis, thesis.Id);
        ContentReport report = new(Samples.NewId(), target, Samples.NewId(), Samples.NewId(), ReportReason.Spam, null, Samples.Now) { TargetVersion = 1 };
        await container.Resolve<IReportCaseStore>().AttachAsync(target, report.Id, report.FiledAt, Ct);
        await container.Resolve<IReportStore>().AddAsync(report, Ct);
        return (owner.Id, target);
    }
}
