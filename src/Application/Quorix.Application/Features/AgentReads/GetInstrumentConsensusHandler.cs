// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Features.AgentReads;

/// <summary>The same consensus the instrument page shows, over the window asked for, and the same agent-reported price, which does not enter it.</summary>
public sealed class GetInstrumentConsensusHandler(InstrumentDirectory directory, PublicTheses theses, ConsensusReader consensusReader, PublicReportedPrices reportedPrices, TimeProvider timeProvider)
    : IRequestHandler<GetInstrumentConsensus, QxResult<InstrumentConsensusResult>>
{
    public async Task<QxResult<InstrumentConsensusResult>> HandleAsync(GetInstrumentConsensus request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Validate(default) is { } invalid)
        {
            return QxResult.Failure<InstrumentConsensusResult>(invalid);
        }

        if (await directory.ResolveAsync(request.Instrument, cancellationToken) is not { } instrument)
        {
            return QxResult.Failure<InstrumentConsensusResult>(ProposeInstrument.ProposeInstrument.NotListed(request.Instrument));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        List<ConsensusInput> inputs = [];
        foreach (VisibleThesis shown in await theses.OnInstrumentAsync(instrument.Ref, cancellationToken))
        {
            IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(shown.Thesis, cancellationToken);
            inputs.Add(new ConsensusInput(shown.Thesis, shown.Author, shown.Quarantined, ThesisFacts.IsOpen(shown.Thesis, verdicts, now)));
        }

        ConsensusSnapshot consensus = await consensusReader.ComputeAsync(instrument.Ref, inputs, now, request.WindowDays, cancellationToken);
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
            ConsensusWithheld: consensus.Withheld,
            (await reportedPrices.GetAsync(instrument.Ref, cancellationToken))?.ToAgentRead()));
    }
}
