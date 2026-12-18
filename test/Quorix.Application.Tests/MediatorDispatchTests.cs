// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;
using Quorix.Application.Infrastructure;

namespace Quorix.Application.Tests;

/// <summary>Proves Medino dispatches through Autofac via <see cref="ApplicationModule"/>, using test-only types.</summary>
public sealed class MediatorDispatchTests
{
    [Fact]
    public async Task GivenARegisteredHandler_WhenARequestIsSent_ThenTheHandlerResponseIsReturned()
    {
        // Arrange
        await using IContainer container = BuildContainer(builder =>
            builder.RegisterType<EchoHandler>().As<IRequestHandler<EchoRequest, string>>().InstancePerLifetimeScope());
        await using ILifetimeScope scope = container.BeginLifetimeScope();
        IMediator mediator = scope.Resolve<IMediator>();

        // Act
        string response = await mediator.SendAsync(new EchoRequest("ping"), TestContext.Current.CancellationToken);

        // Assert
        response.ShouldBe("echo:ping");
    }

    [Fact]
    public async Task GivenTwoBehaviorsRegisteredInOrder_WhenARequestIsSent_ThenTheFirstRegisteredRunsOutermost()
    {
        // Arrange
        List<string> trace = [];
        await using IContainer container = BuildContainer(builder =>
        {
            builder.RegisterInstance(trace);
            builder.RegisterType<EchoHandler>().As<IRequestHandler<EchoRequest, string>>().InstancePerLifetimeScope();
            builder.RegisterGeneric(typeof(FirstBehavior<,>)).As(typeof(IPipelineBehavior<,>)).InstancePerLifetimeScope();
            builder.RegisterGeneric(typeof(SecondBehavior<,>)).As(typeof(IPipelineBehavior<,>)).InstancePerLifetimeScope();
        });
        await using ILifetimeScope scope = container.BeginLifetimeScope();
        IMediator mediator = scope.Resolve<IMediator>();

        // Act
        await mediator.SendAsync(new EchoRequest("ping"), TestContext.Current.CancellationToken);

        // Assert
        trace.ShouldBe(["first:before", "second:before", "second:after", "first:after"]);
    }

    [Fact]
    public async Task GivenAnOpenGenericBehaviorWithoutAnIRequestConstraint_WhenARequestIsSent_ThenItRunsTwice()
    {
        // Arrange: Medino also asks for IPipelineBehavior<object, TResponse>, which an unconstrained open generic closes over.
        List<string> trace = [];
        await using IContainer container = BuildContainer(builder =>
        {
            builder.RegisterInstance(trace);
            builder.RegisterType<EchoHandler>().As<IRequestHandler<EchoRequest, string>>().InstancePerLifetimeScope();
            builder.RegisterGeneric(typeof(UnconstrainedBehavior<,>)).As(typeof(IPipelineBehavior<,>)).InstancePerLifetimeScope();
        });
        await using ILifetimeScope scope = container.BeginLifetimeScope();
        IMediator mediator = scope.Resolve<IMediator>();

        // Act
        await mediator.SendAsync(new EchoRequest("ping"), TestContext.Current.CancellationToken);

        // Assert
        trace.ShouldBe(["unconstrained", "unconstrained"]);
    }

    private static IContainer BuildContainer(Action<ContainerBuilder> register)
    {
        ContainerBuilder builder = new();
        builder.RegisterModule<ApplicationModule>();
        register(builder);
        return builder.Build();
    }

    private sealed record EchoRequest(string Text) : IRequest<string>;

    private sealed class EchoHandler : IRequestHandler<EchoRequest, string>
    {
        public Task<string> HandleAsync(EchoRequest request, CancellationToken cancellationToken) =>
            Task.FromResult($"echo:{request.Text}");
    }

    private sealed class UnconstrainedBehavior<TRequest, TResponse>(List<string> trace) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : notnull
    {
        public Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            trace.Add("unconstrained");
            return next();
        }
    }

    private sealed class FirstBehavior<TRequest, TResponse>(List<string> trace) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>
    {
        public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            trace.Add("first:before");
            TResponse response = await next();
            trace.Add("first:after");
            return response;
        }
    }

    private sealed class SecondBehavior<TRequest, TResponse>(List<string> trace) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>
    {
        public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        {
            trace.Add("second:before");
            TResponse response = await next();
            trace.Add("second:after");
            return response;
        }
    }
}
