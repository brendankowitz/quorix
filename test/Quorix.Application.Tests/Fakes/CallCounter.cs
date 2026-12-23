// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;
using System.Reflection;
using Autofac;

namespace Quorix.Application.Tests.Fakes;

/// <summary>Counts the calls the handlers make to the stores it is registered around, by store and method.</summary>
public sealed class CallCounter
{
    private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);

    public int Total => _calls.Values.Sum();

    public int Of(string method) => _calls.GetValueOrDefault(method);

    public void Reset() => _calls.Clear();

    public override string ToString() => string.Join(", ", _calls.OrderByDescending(c => c.Value).Select(c => $"{c.Key} {c.Value}"));

    public CallCounter Around<T>(ContainerBuilder builder)
        where T : class
    {
        builder.RegisterDecorator<T>((_, _, inner) =>
        {
            T proxy = DispatchProxy.Create<T, Proxy>();
            ((Proxy)(object)proxy).Set(inner, name => _calls.AddOrUpdate($"{typeof(T).Name}.{name}", 1, static (_, n) => n + 1));
            return proxy;
        });
        return this;
    }

    /// <summary>The generated wrapper's base; made by <see cref="Around{T}"/> only.</summary>
    public class Proxy : DispatchProxy
    {
        private object _inner = null!;
        private Action<string> _count = null!;

        internal void Set(object inner, Action<string> count) => (_inner, _count) = (inner, count);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            _count(targetMethod!.Name);
            return targetMethod.Invoke(_inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }
}
