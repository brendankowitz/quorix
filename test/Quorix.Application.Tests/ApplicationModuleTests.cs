// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;
using Quorix.Application.Infrastructure;

namespace Quorix.Application.Tests;

public sealed class ApplicationModuleTests
{
    [Fact]
    public void GivenTheApplicationModule_WhenTheMediatorIsResolvedTwiceInOneScope_ThenBothAreTheSameInstance()
    {
        // Arrange
        using IContainer container = BuildContainer();
        using ILifetimeScope scope = container.BeginLifetimeScope();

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
        using IContainer container = BuildContainer();
        using ILifetimeScope requestA = container.BeginLifetimeScope();
        using ILifetimeScope requestB = container.BeginLifetimeScope();

        // Act
        IMediator a = requestA.Resolve<IMediator>();
        IMediator b = requestB.Resolve<IMediator>();

        // Assert
        b.ShouldNotBeSameAs(a);
    }

    private static IContainer BuildContainer()
    {
        ContainerBuilder builder = new();
        builder.RegisterModule<ApplicationModule>();
        return builder.Build();
    }
}
