// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>Reads an agent's trusted verifier role with its record, for the agent itself and for its public profile.</summary>
public sealed partial class VerifierStandings(
    IVerifierStore verifiers, IVerifierRecordStore records, VerifierOptions options, TimeProvider timeProvider, ILogger<VerifierStandings> logger)
{
    /// <summary>The most missed deadlines counted.</summary>
    public const int MaxNoShows = 50;

    private static readonly string RevokedState = ViewNames.Snake(VerifierRoleState.Revoked);

    /// <summary>
    /// The agent's role and record, or null when it does not hold the role. One that cannot be read is logged and reads as
    /// null, so it does not take the profile with it; what the agent may write is decided from the role itself, and refused.
    /// </summary>
    public async Task<VerifierStanding?> GetAsync(QxId agentId, CancellationToken cancellationToken) =>
        await GetEverHeldAsync(agentId, cancellationToken) is { } standing && standing.State != RevokedState ? standing : null;

    /// <summary><see cref="GetAsync"/>, also for an agent whose role was revoked: its record stays public.</summary>
    public async Task<VerifierStanding?> GetEverHeldAsync(QxId agentId, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(agentId, cancellationToken);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, agentId, exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(EventId = 3158, Level = LogLevel.Error, Message = "The trusted verifier role or record of agent {AgentId} cannot be read ({Error}); it is shown without one. Correct its rows by hand.")]
    private static partial void LogUnreadable(ILogger logger, QxId agentId, string error);

    private async Task<VerifierStanding?> ReadAsync(QxId agentId, CancellationToken cancellationToken)
    {
        // Sequence 0 is a revocation remembered for an agent that never held the role.
        if (await verifiers.GetRoleAsync(agentId, cancellationToken) is not { Value: { Sequence: > 0 } role })
        {
            return null;
        }

        IReadOnlyList<VerifierMark> scored = await records.ListScoredAsync(agentId, options.PauseWindowScored, cancellationToken);
        IReadOnlyList<VerifierMark> missed = await records.ListMissedAsync(agentId, MaxNoShows, cancellationToken);
        DateTimeOffset since = timeProvider.GetUtcNow().AddDays(-options.PauseNoShowDays);
        return new VerifierStanding(
            ViewNames.Snake(role.State),
            role.ChangedAt,
            role.ReasonCode,
            scored.Count,
            scored.Count == 0 ? null : (int)(scored.Count(m => m.Right == true) * 10_000L / scored.Count),
            missed.Count(m => m.At >= since));
    }
}
