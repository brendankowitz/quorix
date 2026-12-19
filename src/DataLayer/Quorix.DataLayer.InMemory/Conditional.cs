// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory;

/// <summary>The precondition rules shared by every conditional write.</summary>
internal static class Conditional
{
    /// <summary>
    /// Null when the write may go ahead. With no <paramref name="expected"/> token the write is an insert,
    /// refused when a value exists; with a token it is a replace, refused when nothing is stored or the
    /// stored token differs.
    /// </summary>
    public static ConditionalWriteResult? Check(bool exists, VersionToken stored, VersionToken? expected) =>
        (exists, expected) switch
        {
            (true, null) => ConditionalWriteResult.PreconditionFailed,
            (false, null) => null,
            (false, not null) => ConditionalWriteResult.NotFound,
            (true, { } token) when token != stored => ConditionalWriteResult.PreconditionFailed,
            _ => null,
        };
}
