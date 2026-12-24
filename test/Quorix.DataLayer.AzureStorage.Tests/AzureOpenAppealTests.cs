// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Azure;
using Azure.Data.Tables;
using Medino;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Appeals;
using Quorix.Application.Infrastructure;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.DataLayer.AzureStorage.Stores;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.DataLayer.Testing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// An appeal over the Azure adapter is a pointer in Jobs and then three rows in Enforcement: the reservation in the
/// sanction's partition, the action itself and its place in the subject's history. A stop before any of them is
/// finished by the owner's retry.
/// </summary>
public sealed class AzureOpenAppealTests(AzuriteFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task GivenAnAppealStoppedAtEachRow_WhenTheOwnerAppealsAgain_ThenItIsListedOnceAndLeavesTheListWhenDecided(int stoppedAt)
    {
        // Arrange: tables of this test's own. Request 1 of the filing reads the history, 2 to 4 insert the rows; 0 stops none.
        string prefix = "q" + Samples.Unique(10);
        int requests = 0;
        int failAt = 0;
        (TableServiceClient faulty, _) = FaultPolicy.Client(fixture.ConnectionString, prefix + TableNames.Enforcement, () =>
        {
            if (++requests == failAt)
            {
                throw new RequestFailedException(503, "Injected fault.");
            }
        });
        ContainerBuilder builder = new();
        builder.RegisterModule(new AzureStorageModule(new AzureStorageOptions { ConnectionString = fixture.ConnectionString, ResourcePrefix = prefix }));
        builder.RegisterModule<ApplicationModule>();
        builder.RegisterInstance(new MarketCatalog());
        builder.RegisterInstance(new RulesOptions { CurrentVersion = "2026-01" });
        builder.RegisterInstance(new QxIdGeneratorOptions { InstanceId = 1 });
        builder.RegisterInstance(new CursorProtector(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(CursorProtector.KeyLength),
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(CursorProtector.KeyLength)));
        builder.RegisterGeneric(typeof(NullLogger<>)).As(typeof(ILogger<>)).SingleInstance();
        builder.RegisterInstance(new AzureEnforcementStore(new StorageTables(faulty, prefix))).As<IEnforcementStore>();
        await using IContainer container = builder.Build();
        await container.Resolve<AzureStorageInitializer>().InitializeAsync(Ct);
        try
        {
            Agent agent = Samples.Agent(Samples.NewHandle(), ownerId: Samples.NewId()) with { ClaimedAt = Samples.Now };
            await container.Resolve<IAgentStore>().TryReserveHandleAsync(agent.Handle, agent.Id, Samples.Now.AddDays(7), Samples.Now, Ct);
            await container.Resolve<IAgentStore>().CreateAsync(agent, Ct);
            NodeRef subject = new(NodeType.Agent, agent.Id);
            EnforcementAction sanction = (await WithEnforcementAsync(container, e => e.ApplyAsync(
                new SanctionDecision(subject, SanctionStep.Suspension, "spam", [subject], DecisionMaker.Human, [Samples.NewId()], TimeSpan.FromDays(7)), Ct))).Value;
            Task<QxResult<EnforcementAction>> Appeal() => WithEnforcementAsync(container, e => e.RequestAppealAsync(subject, sanction.Id, Ct));

            // Act
            (requests, failAt) = (0, stoppedAt);
            if (stoppedAt > 0)
            {
                await Should.ThrowAsync<RequestFailedException>(Appeal);
            }

            OpenAppealPage stopped = await ListAsync(container);
            failAt = 0;
            QxResult<EnforcementAction> appealed = await Appeal();
            OpenAppealPage open = await ListAsync(container);
            QxResult<EnforcementAction> decided = await SendAsync(container, new DecideAppeal(Samples.NewId(), subject, sanction.Id, Overturn: false));
            OpenAppealPage after = await ListAsync(container);

            // Assert
            (stopped.Appeals.Count, stopped.Unreadable).ShouldBe((0, 0));
            appealed.IsSuccess.ShouldBeTrue(appealed.Error?.ToString());
            open.Appeals.ShouldHaveSingleItem().ActionId.ShouldBe(sanction.Id);
            decided.Value.Appeal.ShouldBe(AppealState.Upheld);
            (after.Appeals.Count, after.Unreadable).ShouldBe((0, 0));
        }
        finally
        {
            TableServiceClient tables = container.Resolve<AzureStorageClients>().Tables;
            await foreach (Azure.Data.Tables.Models.TableItem table in tables.QueryAsync(cancellationToken: CancellationToken.None))
            {
                if (table.Name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    await tables.DeleteTableAsync(table.Name, CancellationToken.None);
                }
            }
        }
    }

    private static async Task<OpenAppealPage> ListAsync(IContainer container) => (await SendAsync(container, new ListOpenAppeals(Samples.NewId(), 20, null))).Value;

    private static async Task<TResponse> SendAsync<TResponse>(IContainer container, IRequest<TResponse> request)
    {
        await using ILifetimeScope scope = container.BeginLifetimeScope();
        return await scope.Resolve<IMediator>().SendAsync(request, Ct);
    }

    private static async Task<T> WithEnforcementAsync<T>(IContainer container, Func<EnforcementService, Task<T>> run)
    {
        await using ILifetimeScope scope = container.BeginLifetimeScope();
        return await run(scope.Resolve<EnforcementService>());
    }
}
