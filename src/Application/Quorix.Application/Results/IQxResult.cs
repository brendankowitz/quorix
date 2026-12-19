// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Results;

/// <summary>
/// Implemented by every response type, so pipeline behaviors can short-circuit with a failure of the
/// right type without knowing the success type.
/// </summary>
public interface IQxResult<TSelf>
    where TSelf : IQxResult<TSelf>
{
    /// <summary>True when the request succeeded.</summary>
    bool IsSuccess { get; }

    /// <summary>Creates a failed result.</summary>
    static abstract TSelf FromFailure(QxError failure);
}
