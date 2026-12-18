// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Result of an ETag-conditional update.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Version">The new token when <paramref name="Status"/> is <see cref="ConditionalWriteStatus.Updated"/>.</param>
public sealed record ConditionalWriteResult(ConditionalWriteStatus Status, VersionToken? Version)
{
    /// <summary>A successful update with its new token.</summary>
    public static ConditionalWriteResult Updated(VersionToken version) => new(ConditionalWriteStatus.Updated, version);

    /// <summary>The stored token did not match; re-read and retry.</summary>
    public static ConditionalWriteResult PreconditionFailed { get; } = new(ConditionalWriteStatus.PreconditionFailed, null);

    /// <summary>Nothing is stored under the key.</summary>
    public static ConditionalWriteResult NotFound { get; } = new(ConditionalWriteStatus.NotFound, null);
}
