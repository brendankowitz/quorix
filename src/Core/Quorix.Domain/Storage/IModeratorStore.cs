// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// Who holds the moderator role. A moderator is an owner account whose row here says so; the row is read on every
/// moderator request, so a revocation takes effect at once. Only the platform operator writes it.
/// </summary>
public interface IModeratorStore
{
    /// <summary>
    /// Applies an operator's request unless one with a greater <see cref="ModeratorRoleChange.Order"/> was applied
    /// before: the check and the write are one conditional step, so of requests arriving in any order or at once
    /// the one with the greatest order decides the role. A revocation is remembered (its order with it), not
    /// forgotten, so an older assignment arriving afterwards is <see cref="ModeratorWrite.Stale"/>. Assigning to
    /// an owner that holds the role keeps who assigned it first and when. Repeating the latest request is
    /// <see cref="ModeratorWrite.Unchanged"/>.
    /// </summary>
    Task<ModeratorWrite> ApplyAsync(ModeratorRoleChange change, CancellationToken cancellationToken);

    /// <summary>The owner's role, or null when it holds none.</summary>
    Task<ModeratorAssignment?> GetAsync(QxId ownerId, CancellationToken cancellationToken);
}
