// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer.AzureStorage.TransparencyLog;

/// <summary>Limits of the append-blob transparency log. The defaults are the service's; tests lower them.</summary>
public sealed record AzureTransparencyLogOptions
{
    /// <summary>The service's block limit for one append blob.</summary>
    public const int ServiceMaxBlocksPerBlob = 50_000;

    /// <summary>Hashes in one 4 MiB append block (the block size every service version accepts).</summary>
    public const int ServiceMaxLeavesPerBlock = 4 * 1024 * 1024 / AzureTransparencyLog.HashBytes;

    /// <summary>Blocks after which a segment blob counts as full and the writer rolls to the next one.</summary>
    public int MaxBlocksPerBlob { get; init; } = ServiceMaxBlocksPerBlob;

    /// <summary>Most hashes written in one append block; a larger group is split across blocks.</summary>
    public int MaxLeavesPerBlock { get; init; } = ServiceMaxLeavesPerBlock;

    /// <summary>Largest segment blob in bytes; the default keeps every position within 32 bits.</summary>
    public long MaxSegmentBytes { get; init; } = AzureTransparencyLog.MaxSegmentBytesLimit;

    /// <summary>Most <c>LogLeaves</c> reads in flight at once when a group is checked for replays.</summary>
    public int MaxParallelReads { get; init; } = 16;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxSegmentBytes, AzureTransparencyLog.HashBytes, nameof(MaxSegmentBytes));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxSegmentBytes, AzureTransparencyLog.MaxSegmentBytesLimit, nameof(MaxSegmentBytes));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxParallelReads, 1, nameof(MaxParallelReads));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxBlocksPerBlob, 1, nameof(MaxBlocksPerBlob));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxBlocksPerBlob, ServiceMaxBlocksPerBlob, nameof(MaxBlocksPerBlob));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxLeavesPerBlock, 1, nameof(MaxLeavesPerBlock));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxLeavesPerBlock, ServiceMaxLeavesPerBlock, nameof(MaxLeavesPerBlock));
    }
}
