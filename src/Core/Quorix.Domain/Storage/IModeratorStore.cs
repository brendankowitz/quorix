// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// Who holds the moderator role. A moderator is an owner account with a row here; the row is read on every
/// moderator request, so removing it takes effect at once. Only the platform operator writes it.
/// </summary>
public interface IModeratorStore
{
    /// <summary>Records the role insert-if-absent. False when the owner already holds it; the stored row is kept.</summary>
    Task<bool> AssignAsync(ModeratorAssignment assignment, CancellationToken cancellationToken);

    /// <summary>Removes the role. False when the owner did not hold it.</summary>
    Task<bool> RevokeAsync(QxId ownerId, CancellationToken cancellationToken);

    /// <summary>The owner's role, or null when it holds none.</summary>
    Task<ModeratorAssignment?> GetAsync(QxId ownerId, CancellationToken cancellationToken);
}
