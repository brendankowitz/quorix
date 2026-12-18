// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;
using Medino;

namespace Quorix.Application.Infrastructure;

/// <summary>
/// Registers the application layer in Autofac: Medino's <see cref="IMediator"/>, every handler in this
/// assembly, and the pipeline behaviors. Hosts (API, workers) add it from their <c>Registrations/</c>.
/// </summary>
public sealed class ApplicationModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // One mediator per lifetime scope (per HTTP request or per queue message), so handlers and
        // behaviors resolve from that scope. A single-instance mediator would resolve them from the
        // root container and turn every scoped dependency into a captive singleton.
        builder.Register(c => new Mediator(new AutofacMediatorServiceProvider(c.Resolve<ILifetimeScope>())))
            .As<IMediator>()
            .InstancePerLifetimeScope();

        builder.RegisterAssemblyTypes(ThisAssembly)
            .AsClosedTypesOf(typeof(IRequestHandler<,>))
            .InstancePerLifetimeScope();
        builder.RegisterAssemblyTypes(ThisAssembly)
            .AsClosedTypesOf(typeof(ICommandHandler<>))
            .InstancePerLifetimeScope();
        builder.RegisterAssemblyTypes(ThisAssembly)
            .AsClosedTypesOf(typeof(INotificationHandler<>))
            .InstancePerLifetimeScope();

        // Pipeline behaviors: the first one registered is the outermost (it runs first and finishes last),
        // pinned by MediatorDispatchTests. Register open generics with a request constraint:
        //   builder.RegisterGeneric(typeof(SomeBehavior<,>)).As(typeof(IPipelineBehavior<,>)).InstancePerLifetimeScope();
        //   class SomeBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse> where TRequest : IRequest<TResponse>
        // Medino also asks for IPipelineBehavior<object, TResponse>; without the constraint Autofac closes the
        // behavior over object too, and it runs twice per request.
    }
}
