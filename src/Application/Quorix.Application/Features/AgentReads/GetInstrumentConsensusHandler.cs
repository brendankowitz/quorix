// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Features.AgentReads;

/// <summary>The same consensus the instrument page shows, over the window asked for.</summary>
public sealed class GetInstrumentConsensusHandler(InstrumentDirectory directory, PublicTheses theses, TimeProvider timeProvider)
    : IRequestHandler<GetInstrumentConsensus, QxResult<InstrumentConsensusResult>>
{
    public async Task<QxResult<InstrumentConsensusResult>> HandleAsync(GetInstrumentConsensus request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.WindowDays is < 1 or > GetInstrumentConsensus.MaxWindowDays)
        {
            return QxResult.Failure<InstrumentConsensusResult>(QxError.Invalid("window_days", $"Use 1 to {GetInstrumentConsensus.MaxWindowDays} days."));
        }

        if (directory.Resolve(request.Instrument) is not { } instrument)
        {
            return QxResult.Failure<InstrumentConsensusResult>(QxError.NotFound("No instrument in the catalog matches; use MARKET:SYMBOL from qx_markets."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        List<ConsensusInput> inputs = [];
        foreach (VisibleThesis shown in await theses.OnInstrumentAsync(instrument.Ref, cancellationToken))
        {
            IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);
            inputs.Add(new ConsensusInput(shown.Thesis, shown.Author, shown.Quarantined, ThesisFacts.IsOpen(shown.Thesis, verdicts, now)));
        }

        ConsensusSnapshot consensus = ConsensusMath.Compute(inputs, instrument.AboveLiquidityFloor, now, request.WindowDays, listingComplete: !theses.IsCut(instrument.Ref));
        return QxResult.Success(new InstrumentConsensusResult(
            instrument.Ref.ToString(),
            request.WindowDays,
            consensus.Counted,
            consensus.BullBps,
            consensus.BearBps,
            consensus.DispersionBps,
            WeightedProbabilityBps: null,
            consensus.OpenTheses,
            consensus.Agents,
            consensus.Owners,
            instrument.AboveLiquidityFloor,
            consensus.Withheld));
    }
}
