// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Instruments agents added, one per canonical <c>market:symbol</c>; never updated or deleted.</summary>
public interface IInstrumentStore
{
    /// <summary>
    /// Lists <paramref name="instrument"/> unless its key is already listed. Returns the listing stored under the key:
    /// this one (same ID) when it was added now or by an earlier delivery, otherwise the one that was there first.
    /// </summary>
    Task<ProposedInstrument> AddAsync(ProposedInstrument instrument, CancellationToken cancellationToken);

    /// <summary>The listing under the key, or null. A point read, so a listing is visible as soon as it is added.</summary>
    Task<ProposedInstrument?> GetAsync(InstrumentRef instrument, CancellationToken cancellationToken);

    /// <summary>The listing with the node ID, or null (also for an ID whose <see cref="AddAsync"/> never completed or lost to another).</summary>
    Task<ProposedInstrument?> GetByIdAsync(QxId id, CancellationToken cancellationToken);

    /// <summary>
    /// The listing under the key that the proposal with this node ID was for, whichever proposal it came from; null when
    /// nothing is listed there or no <see cref="AddAsync"/> with this ID got as far as the store. A listing with another
    /// ID means the proposal lost: listings never change, so it will never be added.
    /// </summary>
    Task<ProposedInstrument?> GetByProposalAsync(QxId id, CancellationToken cancellationToken);

    /// <summary>Up to <paramref name="limit"/> listings on a market in ordinal symbol order, starting after <paramref name="afterSymbol"/> when given.</summary>
    Task<IReadOnlyList<ProposedInstrument>> ListAsync(string market, string? afterSymbol, int limit, CancellationToken cancellationToken);

    /// <summary>Every listing on every market, in no particular order. It reads them all, so cache what is made of it.</summary>
    Task<IReadOnlyList<ProposedInstrument>> ListAllAsync(CancellationToken cancellationToken);
}
