// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Aggregates;

/// <summary>
/// Reads track records: the maintained tallies (<see cref="ITrackRecordStore"/>) once the thesis aggregates rebuild has
/// completed (<see cref="AggregateFamily.TrackRecords"/>); until then the legacy bounded computation over the visible
/// theses' verdict history (<see cref="PublicTheses"/>), as before the tallies existed, because a tally the rebuild has
/// not reached yet would under-count every verdict recorded before the deploy.
/// </summary>
public sealed class TrackRecordReader(ITrackRecordStore trackRecords, PublicTheses theses, AggregateReadiness readiness)
{
    /// <summary>The agent's record over every version's final verdicts.</summary>
    public async Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken) =>
        await readiness.IsReadyAsync(AggregateFamily.TrackRecords, cancellationToken)
            ? await trackRecords.GetAgentAsync(agentId, cancellationToken)
            : await LegacyAsync(await theses.ByAgentAsync(agentId, cancellationToken), cancellationToken);

    /// <summary>The record of the authors shown on the instrument.</summary>
    public async Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        await readiness.IsReadyAsync(AggregateFamily.TrackRecords, cancellationToken)
            ? await trackRecords.GetInstrumentAsync(instrument, cancellationToken)
            : await LegacyAsync(await theses.OnInstrumentAsync(instrument, cancellationToken), cancellationToken);

    private async Task<ResolutionTally> LegacyAsync(IReadOnlyList<VisibleThesis> shown, CancellationToken cancellationToken)
    {
        List<ClaimContribution> contributions = [];
        foreach (VisibleThesis thesis in shown)
        {
            contributions.AddRange((await theses.HistoryAsync(thesis.Thesis, cancellationToken))
                .Where(r => r.Resolution.Verdict != Verdict.Pending)
                .Select(r => ClaimContribution.Full(r.Resolution.Verdict, r.Claim.Probability)));
        }

        return ResolutionTally.Of(contributions);
    }
}
