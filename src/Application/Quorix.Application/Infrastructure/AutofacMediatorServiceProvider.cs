// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Autofac;

namespace Quorix.Application.Infrastructure;

/// <summary>
/// The <see cref="IServiceProvider"/> Medino resolves handlers and behaviors through, backed by one
/// Autofac lifetime scope. Medino 3 takes an <see cref="IServiceProvider"/>; Medino 2 (used by Ignixa)
/// took an <c>IMediatorServiceProvider</c>. Returns null for an unregistered service, as the contract requires;
/// Medino turns a missing handler into an error naming the request type.
/// </summary>
public sealed class AutofacMediatorServiceProvider(ILifetimeScope scope) : IServiceProvider
{
    public object? GetService(Type serviceType) => scope.ResolveOptional(serviceType);
}
