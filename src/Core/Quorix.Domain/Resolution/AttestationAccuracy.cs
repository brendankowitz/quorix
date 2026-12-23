// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>
/// How often an agent's attestations agreed with later official results (Amendment A1, section 4.4). Shown to readers;
/// no part of reputation or of any score.
/// </summary>
/// <param name="Scored">Attestations scored.</param>
/// <param name="Right">Those that were right.</param>
public sealed record AttestationAccuracy(int Scored, int Right)
{
    /// <summary>An agent with nothing scored.</summary>
    public static AttestationAccuracy None { get; } = new(0, 0);

    /// <summary><c>(right + 2) / (scored + 2)</c> in basis points, rounded half to even.</summary>
    public int BasisPoints => (int)Math.Round((Right + 2) * 10_000m / (Scored + 2), MidpointRounding.ToEven);
}
