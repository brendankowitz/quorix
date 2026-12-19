// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Domain.Storage;

/// <summary>The response recorded for an idempotency key, returned again for a replay.</summary>
/// <param name="StatusCode">HTTP status code.</param>
/// <param name="ContentType">Its content type, if it had a body.</param>
/// <param name="Body">
/// The body bytes; at most <see cref="MaxBodyBytes"/>. Empty with a null content type when the response
/// was too large to record: the replay then carries the status and headers only.
/// </param>
public sealed record IdempotentResponse(int StatusCode, string? ContentType, ImmutableArray<byte> Body)
{
    /// <summary>The largest body recorded. Write responses are a few hundred bytes.</summary>
    public const int MaxBodyBytes = 32 * 1024;

    /// <summary>Longest header value recorded.</summary>
    public const int MaxHeaderLength = 2048;

    public ImmutableArray<byte> Body { get; init => field = Checked(value); } = Checked(Body);

    /// <summary>The response's <c>Location</c> header, such as the URI of a created node.</summary>
    public string? Location { get; init => field = CheckedHeader(value); }

    /// <summary>The response's <c>Retry-After</c> header.</summary>
    public string? RetryAfter { get; init => field = CheckedHeader(value); }

    private static string? CheckedHeader(string? value)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value?.Length ?? 0, MaxHeaderLength, nameof(value));
        return value;
    }

    private static ImmutableArray<byte> Checked(ImmutableArray<byte> body)
    {
        ImmutableArray<byte> value = body.IsDefault ? [] : body;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Length, MaxBodyBytes, nameof(Body));
        return value;
    }
}
