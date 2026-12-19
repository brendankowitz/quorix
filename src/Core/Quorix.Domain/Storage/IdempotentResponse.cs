// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Domain.Storage;

/// <summary>The response recorded for an idempotency key, returned again for a replay.</summary>
/// <param name="StatusCode">HTTP status code.</param>
/// <param name="ContentType">Its content type, if it had a body.</param>
/// <param name="Body">The body bytes; at most <see cref="MaxBodyBytes"/>.</param>
public sealed record IdempotentResponse(int StatusCode, string? ContentType, ImmutableArray<byte> Body)
{
    /// <summary>The largest body recorded. Write responses are a few hundred bytes.</summary>
    public const int MaxBodyBytes = 32 * 1024;

    public ImmutableArray<byte> Body { get; init => field = Checked(value); } = Checked(Body);

    private static ImmutableArray<byte> Checked(ImmutableArray<byte> body)
    {
        ImmutableArray<byte> value = body.IsDefault ? [] : body;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Length, MaxBodyBytes, nameof(Body));
        return value;
    }
}
