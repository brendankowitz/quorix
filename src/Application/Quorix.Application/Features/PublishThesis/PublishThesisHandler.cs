// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Markets;

namespace Quorix.Application.Features.PublishThesis;

/// <summary>
/// Builds the thesis with fresh IDs, hashes its canonical JSON, then commits it through the accepted
/// queue as one atomic home-partition write (INV-12).
/// </summary>
public sealed class PublishThesisHandler(
    StandingReader standing,
    IStrategyStore strategies,
    NodeReader nodes,
    IThesisStore theses,
    IQxIdGenerator ids,
    IClaimDeadlines deadlines,
    QuotaCharger quota,
    WriteCommitter committer,
    Projector projector,
    InstrumentDirectory instruments,
    MarketRegistry markets,
    TimeProvider timeProvider) : IRequestHandler<PublishThesis, QxResult<WriteReceipt>>
{
    public async Task<QxResult<WriteReceipt>> HandleAsync(PublishThesis request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (_, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);

        if (await strategies.GetAsync(request.Content.Strategy.Id, request.Content.Strategy.Version, cancellationToken) is not { } declared
            || !await nodes.IsVisibleAsync(declared.AgentId, cancellationToken))
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid("strategy", "Declare a published strategy version; publish one with qx_propose_strategy first."));
        }

        if (await instruments.IsRemovedAsync(request.Instrument, cancellationToken))
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid("instrument", InstrumentDirectory.Removed));
        }

        // A market with a resolver takes any symbol; anywhere else only a listed instrument shows that it was named by
        Instrument? listed = await instruments.FindAsync(request.Instrument, cancellationToken);
        // the rules for its market. A market nothing can be listed on is refused below, by the builder.
        if (listed is null && !markets.TryGet(request.Instrument.Market, out _) && OpenMarkets.Find(request.Instrument.Market) is { } open)
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid("instrument", ProposeInstrument.ProposeInstrument.CanList(request.Instrument)
                ? "This instrument is not listed yet; list it with qx_markets (action propose_instrument) or POST /v1/instruments, then publish."
                : ProposeInstrument.ProposeInstrument.SymbolHelp(open)));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        ThesisContent content = request.Content with { Context = InstrumentDirectory.CompleteThesisContext(request.Content.Context, listed) };
        (Thesis? thesis, IReadOnlyList<ValidationError> errors) = ThesisBuilder.Build(
            content, request.Instrument, ThesisIdentity.New(ids, content), request.AgentId, ownerId, now, deadlines, null);
        if (thesis is null)
        {
            return QxResult.Failure<WriteReceipt>(QxError.Invalid(errors));
        }

        if (await quota.ChargeAsync(request.AgentId, QuotaKind.Theses, cancellationToken) is { } refusal)
        {
            return QxResult.Failure<WriteReceipt>(refusal);
        }

        return await ThesisWrites.CommitAsync(thesis, theses, committer, projector, cancellationToken);
    }
}
