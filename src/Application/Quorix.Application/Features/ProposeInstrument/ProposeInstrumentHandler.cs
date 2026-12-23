// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Configuration;
using Quorix.Application.Markets;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.ProposeInstrument;

/// <summary>
/// Lists the instrument unless the catalog or an earlier proposal has it: insert-if-absent under the canonical key, so
/// a repeated or simultaneous proposal is answered with the one listing. The catalog's own data is never touched. A new
/// listing goes through the write path every node does (<see cref="WriteCommitter"/>), so it is finished after a crash
/// and its hash is logged; a proposal that lists nothing is neither, and costs no quota, so a retry of one simply runs
/// again. The one exception is a proposal that loses to another sent at the same time: it was charged before the insert
/// decided, so the caps hold however many arrive at once. A listing a moderator removed keeps its key: proposing it
/// again is refused while the removal stands, and answered with the listing again once an appeal overturns it.
/// </summary>
public sealed class ProposeInstrumentHandler(
    StandingReader standing,
    MarketCatalog catalog,
    IInstrumentStore instruments,
    MarketVerifications verifications,
    QuotaCharger quota,
    ReadVisibility visibility,
    WriteCommitter committer,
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

        // Read first, so a repeat leaves no trace; the insert decides when two arrive at once.
        ProposedInstrument? winner = await visibility.ProposalAsync(proposed.Ref, cancellationToken);
        if (winner is null)
        {
            if (await quota.ChargeAsync(request.AgentId, QuotaKind.Instruments, cancellationToken) is { } refusal)
            {
                return QxResult.Failure<InstrumentListed>(refusal);
            }

            QxResult<WriteReceipt> written = await committer.CommitAsync(
                new PendingWrite(proposed.Node, null, CanonicalJson.Hash(proposed), proposed.ProposedAt, AddAsync, _ => Task.CompletedTask),
                cancellationToken);
            if (written.IsSuccess)
            {
                return QxResult.Success(new InstrumentListed(proposed.Instrument, proposed.Node, Created: true, verification));
            }

            if (winner is null)
            {
                return QxResult.Failure<InstrumentListed>(written.Error!);
            }
        }

        // Asked of the listing that is returned, whether it was read first or won the insert.
        return await visibility.IsRemovedAsync(winner.Node, cancellationToken)
            // Not the answer for an unlisted symbol, which invites this very call; and the listing is not returned.
            ? QxResult.Failure<InstrumentListed>(QxError.Conflict(InstrumentDirectory.Removed))
            : QxResult.Success(new InstrumentListed(winner.Instrument, winner.Node, Created: false, verification));

        async Task<WriteOutcome> AddAsync(CancellationToken ct)
        {
            ProposedInstrument stored = await instruments.AddAsync(proposed, ct);
            if (stored.Id == proposed.Id)
            {
                return WriteOutcome.Created;
            }

            winner = stored;
            return WriteOutcome.Conflict;
        }
    }
}
