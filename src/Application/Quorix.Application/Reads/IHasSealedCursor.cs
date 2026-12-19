// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Reads;

/// <summary>
/// A read answer that can carry a sealed cursor. Sealing is randomized, so when it does, the answer's bytes
/// differ on every request for the same page; its (weak) ETag is therefore computed over
/// <see cref="ValidatorForm"/>, the same answer with the sealed cursor replaced by
/// <see cref="CursorProtector.Validator"/> of the position it seals. Equal items and position give equal
/// ETags; another position gives another.
/// </summary>
public interface IHasSealedCursor
{
    /// <summary>The answer as its ETag sees it, serialised like the answer and never sent; null when this answer holds no sealed cursor, so its bytes are stable and its ETag strong.</summary>
    object? ValidatorForm { get; }
}
