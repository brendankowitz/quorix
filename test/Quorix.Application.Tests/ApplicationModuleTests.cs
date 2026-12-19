// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Autofac.Core;
using Medino;
using Quorix.Application.Infrastructure;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Tests;

public sealed class ApplicationModuleTests
{
    [Fact]
    public void GivenTheApplicationModule_WhenTheMediatorIsResolvedTwiceInOneScope_ThenBothAreTheSameInstance()
    {
        // Arrange
        using TestHost host = new();
        using ILifetimeScope scope = host.Root.BeginLifetimeScope();

        // Act
        IMediator first = scope.Resolve<IMediator>();
        IMediator second = scope.Resolve<IMediator>();

        // Assert
        second.ShouldBeSameAs(first);
    }

    [Fact]
    public void GivenTheApplicationModule_WhenTheMediatorIsResolvedInTwoScopes_ThenEachScopeHasItsOwn()
    {
        // Arrange
        using TestHost host = new();
        using ILifetimeScope requestA = host.Root.BeginLifetimeScope();
        using ILifetimeScope requestB = host.Root.BeginLifetimeScope();

        // Act
        IMediator a = requestA.Resolve<IMediator>();
        IMediator b = requestB.Resolve<IMediator>();

        // Assert
        b.ShouldNotBeSameAs(a);
    }

    [Fact]
    public void GivenNoIdInstanceConfigured_WhenAnIdGeneratorIsNeeded_ThenResolutionFailsNamingTheMissingOption()
    {
        // Arrange
        ContainerBuilder builder = new();
        builder.RegisterModule<ApplicationModule>();
        builder.RegisterInstance(TimeProvider.System);
        using IContainer container = builder.Build();

        // Act
        Exception failure = Should.Throw<DependencyResolutionException>(() => container.Resolve<IQxIdGenerator>());

        // Assert
        (failure.InnerException?.Message ?? failure.Message).ShouldContain(nameof(QxIdGeneratorOptions));
    }

    [Fact]
    public void GivenTheHostServicesAreRegistered_WhenEveryHandlerIsResolved_ThenAllDependenciesAreSatisfied()
    {
        // Arrange
        using TestHost host = new();
        using ILifetimeScope scope = host.Root.BeginLifetimeScope();
        Type[] handlers =
        [
            .. typeof(ApplicationModule).Assembly.GetTypes()
                .Where(t => t is { IsClass: true, IsAbstract: false } && t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))),
        ];

        // Act / Assert
        handlers.ShouldNotBeEmpty();
        foreach (Type handler in handlers)
        {
            Type service = handler.GetInterfaces().First(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>));
            scope.Resolve(service).ShouldBeOfType(handler);
        }
    }
}
