// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Reflection;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>
/// A process that dies at a chosen store call, for tests of recovery: from that call on, no call to a store wrapped by
/// <see cref="Around{T}"/> does anything but throw, clean-up included, until <see cref="Restart"/>.
/// </summary>
public sealed class ProcessStop
{
    private Func<string, object?[], bool>? _at;
    private Func<string, object?[], bool>? _fault;
    private bool _after;
    private bool _dead;

    /// <summary>True once the chosen call was reached.</summary>
    public bool Reached { get; private set; }

    /// <summary>
    /// Arms the stop at the next call that <paramref name="at"/> matches by its method's name and arguments: before it does
    /// anything, or with <paramref name="after"/> once it has taken effect and before its caller hears of it.
    /// </summary>
    public void Arm(Func<string, object?[], bool> at, bool after) => (_at, _after, Reached) = (at, after, false);

    /// <summary>Makes the next call that <paramref name="at"/> matches fail before it does anything; the process and its stores go on.</summary>
    public void FailOnce(Func<string, object?[], bool> at) => (_fault, Reached) = (at, false);

    /// <summary>The next process: the stores answer again.</summary>
    public void Restart() => (_at, _dead) = (null, false);

    /// <summary><paramref name="inner"/>, whose calls end when the process is stopped. The in-memory stores complete at once, so "after" needs no wait.</summary>
    public T Around<T>(T inner)
        where T : class
    {
        T proxy = DispatchProxy.Create<T, StoppingProxy>();
        StoppingProxy stopping = (StoppingProxy)(object)proxy;
        (stopping.Inner, stopping.Stop) = (inner, this);
        return proxy;
    }

    private object? Call(object inner, MethodInfo method, object?[] arguments)
    {
        if (_fault?.Invoke(method.Name, arguments) == true)
        {
            (_fault, Reached) = (null, true);
            throw new IOException("The call failed.");
        }

        bool here = !_dead && _at?.Invoke(method.Name, arguments) == true;
        (_dead, Reached) = (_dead || here, Reached || here);
        if (_dead && !(here && _after))
        {
            throw new IOException("The process has stopped.");
        }

        object? result = method.Invoke(inner, BindingFlags.DoNotWrapExceptions, null, arguments, null);
        return here ? throw new IOException("The process has stopped.") : result;
    }

    /// <summary>The generated wrapper's base; made by <see cref="Around{T}"/> only.</summary>
    public class StoppingProxy : DispatchProxy
    {
        internal object Inner { get; set; } = null!;

        internal ProcessStop Stop { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Stop.Call(Inner, targetMethod!, args ?? []);
    }
}
