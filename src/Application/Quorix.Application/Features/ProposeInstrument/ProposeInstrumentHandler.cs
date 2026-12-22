// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Markets;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ProposeInstrument;

/// <summary>
/// Lists the instrument unless the catalog or an earlier proposal has it: insert-if-absent under the canonical key, so
/// a repeated or simultaneous proposal is answered with the one listing. The catalog's own data is never touched.
/// </summary>
public sealed class ProposeInstrumentHandler(
    StandingReader standing,
    MarketCatalog catalog,
    IInstrumentStore instruments,
    MarketVerifications verifications,
    IQxIdGenerator ids,
    TimeProvider timeProvider) : IRequestHandler<ProposeInstrument, QxResult<InstrumentListed>>
{
    public async Task<QxResult<InstrumentListed>> HandleAsync(ProposeInstrument request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        ProposedInstrument proposed = request.Listing(ids.NewId(), ownerId, timeProvider.GetUtcNow());
        MarketVerification verification = verifications.Of(proposed.Ref);
        if (catalog.FindInstrument(proposed.Ref) is { } known)
        {
            return QxResult.Success(new InstrumentListed(known, Node: null, Created: false, verification));
        }

        // Read first, so a repeat leaves no pointer row behind; the insert decides when two arrive at once.
        ProposedInstrument stored = await instruments.GetAsync(proposed.Ref, cancellationToken) ?? await instruments.AddAsync(proposed, cancellationToken);
        return QxResult.Success(new InstrumentListed(stored.Instrument, stored.Node, stored.Id == proposed.Id, verification));
    }
}
