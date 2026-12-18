// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>Theses with their claims and versions, plus the server-set facts about them (entry price, verdicts).</summary>
public interface IThesisStore
{
    /// <summary>
    /// Writes one thesis version with all its claims atomically (one batch in the thesis's partition):
    /// either the version row, its claim rows and the updated head are all stored, or none are.
    /// Idempotent: replaying the same version with the same <paramref name="hash"/> returns
    /// <see cref="WriteOutcome.AlreadyExists"/>; a different hash for an existing version returns
    /// <see cref="WriteOutcome.Conflict"/>. Never overwrites a stored version.
    /// </summary>
    Task<WriteOutcome> PublishAsync(Thesis thesis, ContentHash hash, CancellationToken cancellationToken);

    /// <summary>Reads one version, or the latest when <paramref name="version"/> is null. Returns null when absent.</summary>
    Task<Thesis?> GetAsync(QxId thesisId, int? version, CancellationToken cancellationToken);

    /// <summary>Latest versions of an agent's theses, newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<Thesis>> ListByAgentAsync(QxId agentId, int limit, CancellationToken cancellationToken);

    /// <summary>Latest versions of theses on an instrument, newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<Thesis>> ListByInstrumentAsync(InstrumentRef instrument, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Records the server-stamped entry reference for a thesis version. Insert-if-absent: returns true
    /// when stamped now, false when an entry was already stamped (the existing entry is kept).
    /// </summary>
    Task<bool> TryStampEntryAsync(VersionRef thesis, PriceObservation entry, CancellationToken cancellationToken);

    /// <summary>The stamped entry reference, or null before it is stamped.</summary>
    Task<PriceObservation?> GetEntryAsync(VersionRef thesis, CancellationToken cancellationToken);

    /// <summary>
    /// Records a final verdict for a claim. Insert-if-absent: returns true when recorded now, false
    /// when the claim already has a verdict (which is kept). Pending verdicts are not recorded.
    /// </summary>
    /// <exception cref="ArgumentException">The verdict is <see cref="Verdict.Pending"/>.</exception>
    Task<bool> TryRecordResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken);

    /// <summary>Verdicts recorded for a thesis version's claims.</summary>
    Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken);
}
