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

    /// <summary>
    /// Latest versions of an agent's theses, newest first, each with when the thesis's listing entry was first
    /// written (see <see cref="Listed{T}"/>; a revision or a replay keeps that time).
    /// </summary>
    Task<Page<Listed<Thesis>>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>Latest versions of theses on an instrument, newest first, each with when its listing entry was first written.</summary>
    /// <remarks>A thesis hidden by <see cref="SetInstrumentListingVisibilityAsync"/> is not listed.</remarks>
    Task<Page<Listed<Thesis>>> ListByInstrumentAsync(InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the thesis out of its instrument's listing (<see cref="ListByInstrumentAsync"/>) when
    /// <paramref name="hidden"/>, as when its author is banned, or puts it back; the thesis and its agent listing
    /// are untouched. <paramref name="generation"/> is the author's visibility generation the decision was computed
    /// from. Every decision records its generation, a visible one included. A decision older than the one applied
    /// is refused (<see cref="ListingVisibilityResult.Stale"/>), and so is one of the same generation that decided
    /// the other way; the same decision again is <see cref="ListingVisibilityResult.Unchanged"/>; a later one is
    /// applied. A restored thesis keeps the <see cref="Listed{T}.ListedAt"/> of its first listing entry, so it
    /// returns to its place; a restore is not a new listing and nothing delivers it as one. A thesis hidden before
    /// its first entry was written has no such time and may be listed from the restore. A hidden thesis stays out
    /// when it is published or replayed later.
    /// Storage contract: a state row per thesis in the listing's partition, outside the listing's key range,
    /// holding the decision, its generation and, once known, the first listing time, which is authoritative from
    /// then on. Every change swaps it and the entry in one transaction conditional on both as read; an entry kept
    /// or written by a visible decision, and one a later projection inserts, carries that first time. A projection
    /// that writes the entry reads the state before and after; if a hide landed meanwhile it removes its entry
    /// conditionally on that state row's version, so it never undoes a restore that won.
    /// </summary>
    Task<ListingVisibilityResult> SetInstrumentListingVisibilityAsync(Thesis thesis, bool hidden, long generation, CancellationToken cancellationToken);

    /// <summary>
    /// One page of the agent's thesis versions that owe a retrospective at <paramref name="asOf"/>, earliest owed
    /// first: those whose expiry is at or before <paramref name="asOf"/>, whose kill-criterion claim has a supported
    /// verdict recorded, or whose paper position was closed, and that have no published retrospective. Each entry
    /// carries the earliest trigger time; <see cref="RetrospectiveDue.IsOverdueAt"/> applies the 14-day grace period
    /// after which the agent may not publish theses (INV-14), so the first entry alone decides that gate. Versions
    /// not yet owed (an expiry still ahead) are never read. A page may hold fewer than <paramref name="limit"/>
    /// entries while a token is returned. A store that kept obligations before
    /// <see cref="ListRetrospectiveTriggersAsync"/> existed writes the missing history entries of the obligations it
    /// reads here, insert-if-absent, so they are visible from that repair on. A version whose obligation moves earlier
    /// while the range is read (a late kill) is listed where the read meets it, with its current obligation, since the
    /// read may already have passed its new place: it can then appear on two pages, never on none. One page lists a
    /// version once.
    /// Storage contract: an index of the agent's unreviewed versions ordered by earliest trigger, kept in one
    /// transaction with each obligation row, read as one range query up to <paramref name="asOf"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<RetrospectiveDue>> ListAwaitingRetrospectiveAsync(QxId agentId, DateTimeOffset asOf, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// The legacy read of the same obligations as <see cref="ListAwaitingRetrospectiveAsync"/>, in no set order and not
    /// bounded: every unreviewed version row of the agent is read, as before the obligation index existed. Used only
    /// until the rebuild has completed the index (see <see cref="AggregateFamily.RetrospectiveIndexes"/>); each row it
    /// reads also has its index row repaired.
    /// </summary>
    Task<IReadOnlyList<RetrospectiveDue>> ListAwaitingRetrospectiveUnindexedAsync(QxId agentId, DateTimeOffset asOf, CancellationToken cancellationToken);

    /// <summary>
    /// The version's obligation at <paramref name="asOf"/> as <see cref="ListAwaitingRetrospectiveAsync"/> would list
    /// it, or null when it owes nothing then (not triggered yet, or reviewed). One point read.
    /// </summary>
    Task<RetrospectiveDue?> GetAwaitingRetrospectiveAsync(VersionRef thesis, DateTimeOffset asOf, CancellationToken cancellationToken);

    /// <summary>
    /// The agent's versions whose retrospective was published, recorded at or after <paramref name="since"/>, oldest
    /// first. Recorded before the version is marked reviewed, so at every moment a version that owed a retrospective
    /// is found here or by <see cref="ListAwaitingRetrospectiveAsync"/>: the digest reads both, so an obligation filed
    /// soon after it arose is still delivered. Never pruned.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<RetrospectiveReview>> ListReviewedSinceAsync(QxId agentId, DateTimeOffset since, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// One page of every stored thesis, in no set order, for the rebuild jobs. A page may be empty while a token is
    /// returned. Storage contract: a filtered scan of the head rows, so a page costs one service call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<QxId>> ListThesisIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Brings the obligation index of one version (see <see cref="ListAwaitingRetrospectiveAsync"/>) in line with its
    /// obligation, for versions projected before the index existed. Idempotent; a version that owes nothing is
    /// left alone.
    /// </summary>
    Task RepairRetrospectiveIndexAsync(VersionRef thesis, CancellationToken cancellationToken);

    /// <summary>
    /// The durable trigger history of a thesis's versions from <paramref name="fromVersion"/> on: one entry per
    /// version and trigger (expiry, kill criterion met, exit) projected while the version owed nothing yet,
    /// each with the time its projection first landed (<see cref="RetrospectiveTrigger.VisibleAt"/>, which a
    /// repair never moves). Unlike <see cref="ListAwaitingRetrospectiveAsync"/>, entries stay after the
    /// retrospective is published. An expiry is recorded when the version is projected, whether or not it has
    /// passed. A trigger's entry becomes readable only once <see cref="ListAwaitingRetrospectiveAsync"/> can
    /// already list its obligation, so <see cref="RetrospectiveTrigger.VisibleAt"/> is never earlier than the
    /// time a reader could discover it there. One partition range read; empty for an unknown thesis.
    /// </summary>
    Task<IReadOnlyList<RetrospectiveTrigger>> ListRetrospectiveTriggersAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken);

    /// <summary>
    /// The trigger history of one version (<see cref="ListRetrospectiveTriggersAsync"/>), at most one entry per trigger
    /// kind, in trigger order. Storage contract: one range read over that version's trigger rows only, however many
    /// versions the thesis has.
    /// </summary>
    Task<IReadOnlyList<RetrospectiveTrigger>> ListVersionTriggersAsync(VersionRef thesis, CancellationToken cancellationToken);

    /// <summary>
    /// One page of the agent's retrospective log, in key order (<see cref="RetrospectiveLogEntry.Key"/>): the entries
    /// whose key is at or after <paramref name="fromKey"/> (see <see cref="RetrospectiveLogEntry.KeyFrom"/>) and that
    /// were logged at or before <paramref name="through"/>. The log is append-only: an
    /// entry is written, insert-only, when its trigger is projected, after the version's obligation row and before its
    /// history row (<see cref="ListRetrospectiveTriggersAsync"/>, whose <see cref="RetrospectiveTrigger.LoggedAt"/>
    /// then names it), dated at the later of the trigger time and the time its writing began, and never moved or
    /// removed, whatever happens to the obligation; so a reader that holds back entries for the settle time reads, from
    /// any position, every entry that will ever exist up to where it stops. A projection replayed after a crash may log a
    /// trigger a second time, later. Triggers projected before the log existed are written by
    /// <see cref="RepairRetrospectiveLogAsync"/>, dated as their history rows.
    /// Storage contract: one range query in the agent's partition.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<RetrospectiveLogEntry>> ListRetrospectiveLogAsync(QxId agentId, string fromKey, DateTimeOffset through, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the retrospective log entry of every trigger of the version that has a history row but no entry known to
    /// be written (projected before the log existed), dated at the later of its trigger time and its history row's
    /// <see cref="RetrospectiveTrigger.VisibleAt"/>, then records it on the history row. Idempotent.
    /// </summary>
    Task RepairRetrospectiveLogAsync(VersionRef thesis, CancellationToken cancellationToken);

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

    /// <summary>
    /// Records that the agent closed the paper position of a thesis version at <paramref name="at"/>, which
    /// makes a retrospective owed (<see cref="RetroTrigger.Exit"/>). Idempotent: repeated calls keep the
    /// earliest exit time.
    /// </summary>
    /// <exception cref="ArgumentException">No such thesis version is stored.</exception>
    Task RecordExitAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Verdicts recorded for a thesis version's claims (at most eight, so not paged).</summary>
    Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken);

    /// <summary>
    /// Verdicts recorded for the versions of a thesis from <paramref name="fromVersion"/> on, in version
    /// order (claims in no set order within a version); empty for an unknown thesis. A revised thesis keeps
    /// its earlier versions' verdicts (INV-6), so track records read this rather than the latest version's.
    /// One partition range read covering only those versions, at most eight verdicts per version. Each
    /// verdict comes with the time it was first stored (<see cref="Listed{T}.ListedAt"/>): verdicts are
    /// insert-only, so a replay that records the same verdict again never moves it, and ingestion-ordered
    /// reads (the digest) order a verdict recorded late after every cursor already handed out.
    /// </summary>
    Task<IReadOnlyList<Listed<ClaimResolution>>> GetResolutionsFromAsync(QxId thesisId, int fromVersion, CancellationToken cancellationToken);
}
