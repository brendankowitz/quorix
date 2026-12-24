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

    /// <summary>
    /// Reads one version, or the latest when <paramref name="version"/> is null. Returns null when absent. Like every read
    /// that returns a thesis, it sets <see cref="Thesis.ClosedAt"/> to the first exit recorded for the version, also after its
    /// retrospective is published. Storage contract: the exit's marker is in the range that holds the version's claims, so it
    /// costs no further call.
    /// </summary>
    Task<Thesis?> GetAsync(QxId thesisId, int? version, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="GetAsync"/> for an anonymous read whose work must be bounded: when storage answers in more parts than the
    /// adapter follows, this fails as a storage fault and never returns a thesis without some of its claims.
    /// <see cref="GetAsync"/> itself, which reads however many parts there are, is for every other caller.
    /// </summary>
    Task<Thesis?> GetBoundedAsync(QxId thesisId, int? version, CancellationToken cancellationToken);

    /// <summary>
    /// The version of the thesis that asserts <paramref name="claimId"/>, or null when none does. A claim belongs to one
    /// version. A keyed read, whatever the number of versions, once the version's projections are written; until then the first
    /// read that finds the claim looks through the versions. Pass a thesis known to assert the claim, by its edge.
    /// </summary>
    Task<VersionRef?> FindClaimVersionAsync(QxId thesisId, QxId claimId, CancellationToken cancellationToken);

    /// <summary>
    /// The hash the version was accepted with, or the latest version's hash when <paramref name="version"/> is null.
    /// Null when that version or its hash is absent. Reads only the stored hash.
    /// </summary>
    Task<ContentHash?> GetHashAsync(QxId thesisId, int? version, CancellationToken cancellationToken);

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
    /// after which the agent may not publish theses (INV-14). Versions not yet owed (an expiry still ahead) are never
    /// read. A page may hold fewer than <paramref name="limit"/> entries while a token is returned. A trigger whose
    /// history entry a crash left unwritten gets it here, insert-if-absent, so it is visible from that repair on. A version whose obligation moves earlier
    /// (a late kill or exit) keeps its old place as well as its new one until it is reviewed, so every read whose cursor
    /// already passed the new place still meets it at the old one, with its current obligation: a listing can show it
    /// once more per such move, never not at all. One page lists a version once.
    /// Storage contract: an index of the agent's unreviewed versions ordered by earliest trigger, kept in one
    /// transaction with each obligation row, read as one range query up to <paramref name="asOf"/>. Moving an
    /// obligation earlier adds an index entry and keeps the old one as a forwarding pointer; a pointer of a reviewed
    /// version is removed by the listing that meets it.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<RetrospectiveDue>> ListAwaitingRetrospectiveAsync(QxId agentId, DateTimeOffset asOf, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// The version's obligation at <paramref name="asOf"/> as <see cref="ListAwaitingRetrospectiveAsync"/> would list
    /// it, or null when it owes nothing then (not triggered yet, or reviewed). One point read.
    /// </summary>
    Task<RetrospectiveDue?> GetAwaitingRetrospectiveAsync(VersionRef thesis, DateTimeOffset asOf, CancellationToken cancellationToken);

    /// <summary>
    /// One page of every stored thesis, in no set order, for the aggregates rebuild. A page may be empty while a token is
    /// returned. Storage contract: a filtered scan of the head rows, so a page costs one service call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<QxId>> ListThesisIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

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
    /// trigger a second time, later.
    /// Storage contract: one range query in the agent's partition.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<RetrospectiveLogEntry>> ListRetrospectiveLogAsync(QxId agentId, string fromKey, DateTimeOffset through, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Records the server-stamped entry reference for a thesis version, with the source that supplied it.
    /// Insert-if-absent: returns true when stamped now, false when an entry was already stamped (the existing entry is
    /// kept).
    /// </summary>
    Task<bool> TryStampEntryAsync(VersionRef thesis, StampedEntry entry, CancellationToken cancellationToken);

    /// <summary>The stamped entry reference and its source, or null before it is stamped.</summary>
    Task<StampedEntry?> GetEntryAsync(VersionRef thesis, CancellationToken cancellationToken);

    /// <summary>
    /// Records the issuer a fundamentals source identified for a thesis version's instrument near its acceptance (an
    /// opaque id of the source's, such as an EDGAR CIK), so a ticker reassigned later never moves its claims to another
    /// company. Insert-if-absent: returns true when bound now, false when an issuer was already bound (it is kept).
    /// </summary>
    Task<bool> TryBindIssuerAsync(VersionRef thesis, string issuer, CancellationToken cancellationToken);

    /// <summary>The issuer bound to a thesis version, or null when none was established.</summary>
    Task<string?> GetIssuerAsync(VersionRef thesis, CancellationToken cancellationToken);

    /// <summary>
    /// Keeps the final verdict chosen for a claim before anything acts on it, so that a run that stops before
    /// <see cref="TryRecordResolutionAsync"/> can be finished without asking a source again. Insert-if-absent: returns the
    /// one kept, which may be an earlier one. It is not the claim's verdict: no other read returns it.
    /// </summary>
    /// <exception cref="ArgumentException">The verdict is <see cref="Verdict.Pending"/>.</exception>
    Task<ClaimResolution> ChooseResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken);

    /// <summary>The verdict kept by <see cref="ChooseResolutionAsync"/>, or null when none was.</summary>
    Task<ClaimResolution?> GetChosenResolutionAsync(VersionRef thesis, QxId claimId, CancellationToken cancellationToken);

    /// <summary>
    /// Records a final verdict for a claim. Insert-if-absent: returns true when recorded now, false
    /// when the claim already has one (which is kept). Pending verdicts are not recorded. A verdict of trusted verifiers
    /// (<see cref="VerificationLevel.Verified"/>) is kept apart from the official one: each is recorded once, in either
    /// order, and every read returns the official one when there is one. Only an official verdict on a kill criterion
    /// makes a retrospective owed, because an obligation cannot be taken back if an official result later disagrees.
    /// </summary>
    /// <exception cref="ArgumentException">The verdict is <see cref="Verdict.Pending"/>.</exception>
    Task<bool> TryRecordResolutionAsync(ClaimResolution resolution, CancellationToken cancellationToken);

    /// <summary>
    /// Records that the author closed a thesis version at <paramref name="at"/>, which makes a retrospective owed
    /// (<see cref="RetroTrigger.Exit"/>) and is read back as <see cref="Thesis.ClosedAt"/>. Idempotent: the first time recorded is
    /// kept for good and is the obligation's too; the version reads as closed from the first write on, and a call repeated
    /// after a crash finishes the first one with its time. Does nothing for a version whose retrospective is published.
    /// </summary>
    /// <exception cref="ArgumentException">No such thesis version is stored.</exception>
    Task RecordExitAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Verdicts recorded for a thesis version's claims (at most eight, so not paged).</summary>
    Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsync(VersionRef thesis, CancellationToken cancellationToken);

    /// <summary>
    /// The verdicts a thesis version's claims had at <paramref name="at"/>. A claim whose official verdict came later shows the
    /// trusted verifiers' if they had settled it by then.
    /// </summary>
    Task<IReadOnlyList<ClaimResolution>> GetResolutionsAsOfAsync(VersionRef thesis, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// The verdict recorded for one claim of a thesis version, or null. Unlike <see cref="GetResolutionsAsync"/>, it does not
    /// fail when the verdict of another claim does not read.
    /// </summary>
    Task<ClaimResolution?> GetResolutionAsync(VersionRef thesis, QxId claimId, CancellationToken cancellationToken);

    /// <summary>
    /// Records the resolution job's latest check of a claim that has no verdict yet, replacing the previous one. Not
    /// part of the record: a check only tells readers what the claim is waiting for.
    /// </summary>
    Task RecordClaimCheckAsync(VersionRef thesis, ClaimCheck check, CancellationToken cancellationToken);

    /// <summary>The latest check of each of a thesis version's claims that has one (at most eight, so not paged).</summary>
    Task<IReadOnlyList<ClaimCheck>> GetClaimChecksAsync(VersionRef thesis, CancellationToken cancellationToken);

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
