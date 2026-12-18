// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>An opaque concurrency token (an ETag). Updates that carry a stale token fail.</summary>
public readonly record struct VersionToken
{
    /// <summary>Wraps a token.</summary>
    /// <exception cref="ArgumentException">The token is empty.</exception>
    public VersionToken(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        Value = value;
    }

    /// <summary>The token text.</summary>
    public string Value { get; }

    public override string ToString() => Value;
}
