// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Results;

/// <summary>Creates <see cref="QxResult{T}"/> values.</summary>
public static class QxResult
{
    public static QxResult<T> Success<T>(T value) => new(value, null);

    public static QxResult<T> Failure<T>(QxError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new QxResult<T>(default, error);
    }
}
