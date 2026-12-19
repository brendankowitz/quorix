// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Results;

/// <summary>The outcome of a request: a value or a <see cref="QxError"/>. Expected failures never throw.</summary>
/// <remarks>Create instances with <see cref="QxResult.Success{T}"/> and <see cref="QxResult.Failure{T}"/>.</remarks>
public sealed class QxResult<T> : IQxResult<QxResult<T>>
{
    private readonly T? _value;

    internal QxResult(T? value, QxError? error)
    {
        _value = value;
        Error = error;
    }

    public bool IsSuccess => Error is null;

    /// <summary>The failure, or null on success.</summary>
    public QxError? Error { get; }

    /// <summary>The value.</summary>
    /// <exception cref="InvalidOperationException">The result is a failure.</exception>
    public T Value => IsSuccess ? _value! : throw new InvalidOperationException($"The request failed ({Error!.Code}); read Error instead of Value.");

    static QxResult<T> IQxResult<QxResult<T>>.FromFailure(QxError failure) => QxResult.Failure<T>(failure);

    public override string ToString() => IsSuccess ? $"Success({_value})" : $"Failure({Error!.Code})";
}
