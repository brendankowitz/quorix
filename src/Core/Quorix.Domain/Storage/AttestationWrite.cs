// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The outcome of writing part of an attestation's history.</summary>
public enum AttestationWrite
{
    /// <summary>Stored now.</summary>
    Written = 1,

    /// <summary>The agent already has this record (its first report, that correction or a withdrawal); nothing was written.</summary>
    AlreadyExists = 2,

    /// <summary>An official result closed the claim before this report; nothing was written.</summary>
    Closed = 3,

    /// <summary>What the write follows is not stored: the agent has no report on the claim, or no correction before this one; nothing was written.</summary>
    NotFound = 4,

    /// <summary>Other writes to the claim kept winning; nothing was written and the caller may send it again.</summary>
    Contended = 5,

    /// <summary>The agent withdrew its report, which takes no corrections since; nothing was written.</summary>
    Withdrawn = 6,

    /// <summary>A later standing decision is stored for the agent than the one this report came with, or the opposite one of the same generation; nothing was written. Read the standing again and send it with that.</summary>
    Outdated = 7,
}
