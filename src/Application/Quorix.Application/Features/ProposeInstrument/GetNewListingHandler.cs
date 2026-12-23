// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Markets;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ProposeInstrument;

public sealed class GetNewListingHandler(IInstrumentStore instruments, MarketVerifications verifications) : IRequestHandler<GetNewListing, QxResult<InstrumentListed>>
{
    public async Task<QxResult<InstrumentListed>> HandleAsync(GetNewListing request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await instruments.GetByIdAsync(request.Id, cancellationToken) is { } listing
            ? QxResult.Success(new InstrumentListed(listing.Instrument, listing.Node, Created: true, verifications.Of(listing.Ref)))
            : QxResult.Failure<InstrumentListed>(QxError.NotFound("No listed instrument has that ID."));
    }
}
