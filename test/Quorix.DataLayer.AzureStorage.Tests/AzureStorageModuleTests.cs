// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Tests;

public sealed class AzureStorageModuleTests
{
    [Fact]
    public async Task GivenTheModule_WhenResolvingEveryStorageInterface_ThenEachResolvesToOneSharedInstance()
    {
        ContainerBuilder builder = new();
        builder.RegisterModule(new AzureStorageModule(new AzureStorageOptions { ConnectionString = AzuriteFixture.DevelopmentStorage, ResourcePrefix = "m" }));
        await using IContainer container = builder.Build();

        Type[] interfaces =
        [
            typeof(IAgentStore), typeof(IOwnerStore), typeof(IThesisStore), typeof(IStrategyStore), typeof(ILearningStore),
            typeof(IContentStore), typeof(IEdgeStore), typeof(IVoteStore), typeof(IEndorsementStore), typeof(IDueClaimStore),
            typeof(IEnforcementStore), typeof(IQuotaStore), typeof(ITransparencyLog), typeof(IAcceptedQueue),
            typeof(IAgentClaimStore), typeof(IRulesAcknowledgementStore), typeof(IReportStore), typeof(IInstrumentStore), typeof(IReportedPriceStore),
        ];
        foreach (Type type in interfaces)
        {
            container.Resolve(type).ShouldBeSameAs(container.Resolve(type), type.Name);
        }

        container.Resolve<AzureStorageInitializer>().ShouldNotBeNull();
    }

    [Fact]
    public void GivenNoConnectionStringAndNoServiceUris_WhenCreatingClients_ThenAClearErrorIsRaised() =>
        Should.Throw<InvalidOperationException>(() => AzureStorageClients.Create(new AzureStorageOptions()));

    [Fact]
    public void GivenAMalformedConnectionStringHoldingAKey_WhenCreatingClients_ThenTheErrorQuotesNoPartOfIt()
    {
        // Arrange
        const string Secret = "SuperSecretAccountKeyValue0123456789";

        // Act
        InvalidOperationException error = Should.Throw<InvalidOperationException>(
            () => AzureStorageClients.Create(new AzureStorageOptions { ConnectionString = $"AccountKey={Secret};{Secret} not a pair" }));

        // Assert
        error.ToString().ShouldNotContain(Secret);
        error.InnerException.ShouldBeNull();
    }

    [Fact]
    public void GivenCiWithoutTheStorageVariable_WhenResolvingTheConnectionString_ThenItFailsNamingTheVariable()
    {
        InvalidOperationException error = Should.Throw<InvalidOperationException>(
            () => AzuriteFixture.ResolveConnectionString(name => name == "CI" ? "true" : null));
        error.Message.ShouldContain(AzuriteFixture.ConnectionStringVariable);
    }

    [Fact]
    public void GivenALocalRunWithoutTheStorageVariable_WhenResolvingTheConnectionString_ThenAzuriteIsUsed() =>
        AzuriteFixture.ResolveConnectionString(_ => null).ShouldBe(AzuriteFixture.DevelopmentStorage);

    [Fact]
    public void GivenTheStorageVariable_WhenResolvingTheConnectionString_ThenItWins() =>
        AzuriteFixture.ResolveConnectionString(name => name == AzuriteFixture.ConnectionStringVariable ? "x" : "true").ShouldBe("x");
}
