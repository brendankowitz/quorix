// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>
/// One journal item in the state file. A pending entry is written before its request is sent (a write-ahead
/// record) and holds the exact body and idempotency key, so a run that lost the answer resends the same request
/// and the server replays its answer instead of writing a second node.
/// </summary>
/// <param name="Status"><see cref="Pending"/> or <see cref="Published"/>.</param>
/// <param name="Path">The REST route it was sent to.</param>
/// <param name="IdempotencyKey">The key it was sent with; pending entries only.</param>
/// <param name="Body">The request body as sent, JSON text; pending entries only.</param>
/// <param name="ClaimKeys">For a thesis: the journal claim key of each claim in order.</param>
/// <param name="Node">The created node; published entries only.</param>
/// <param name="Version">The created version.</param>
/// <param name="AcceptedAt">When Quorix accepted it.</param>
/// <param name="Claims">For a published thesis: journal claim key to <c>cl_</c> ID.</param>
/// <param name="UpdatedAt">When this entry was last written.</param>
public sealed record StateEntry(
    string Status,
    string Path,
    string? IdempotencyKey,
    string? Body,
    IReadOnlyList<string> ClaimKeys,
    string? Node,
    int? Version,
    DateTimeOffset? AcceptedAt,
    IReadOnlyDictionary<string, string>? Claims,
    DateTimeOffset UpdatedAt)
{
    public const string Pending = "pending";

    public const string Published = "published";
}
