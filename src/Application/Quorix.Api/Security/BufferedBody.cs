// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Api.Errors;

namespace Quorix.Api.Security;

/// <summary>The request body, read once with a size cap and kept for signature, digest and idempotency checks.</summary>
public sealed record BufferedBody(byte[] Bytes)
{
    /// <summary>The largest agent write accepted.</summary>
    public const int MaxBytes = 256 * 1024;

    /// <summary>Reads (once) and rewinds the body; null after writing a 413 when it is too large.</summary>
    public static async Task<BufferedBody?> ReadAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Features.Get<BufferedBody>() is { } existing)
        {
            return existing;
        }

        if (context.Request.ContentLength > MaxBytes)
        {
            await Problems.WriteAsync(context, Problems.Codes.PayloadTooLarge, $"Keep request bodies to {MaxBytes / 1024} KiB or less.");
            return null;
        }

        context.Request.EnableBuffering(bufferThreshold: 64 * 1024, bufferLimit: MaxBytes);
        using MemoryStream copy = new();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (copy.Length + read > MaxBytes)
            {
                await Problems.WriteAsync(context, Problems.Codes.PayloadTooLarge, $"Keep request bodies to {MaxBytes / 1024} KiB or less.");
                return null;
            }

            copy.Write(chunk, 0, read);
        }

        context.Request.Body.Position = 0;
        BufferedBody body = new(copy.ToArray());
        context.Features.Set(body);
        return body;
    }
}
