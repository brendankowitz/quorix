// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Globalization;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;
using Quorix.Scoring.Reputation;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Shows the stored board. The figures are the last run's, but whether an agent may be listed, and its tier, owner and
/// model, are read now, so a ban since the run takes effect at once; the ranks are given after the hidden agents are
/// removed, so they leave no gap. Agents are read one at a time, because <see cref="ReadVisibility"/> is not thread-safe.
/// </summary>
public sealed partial class GetLeaderboardsViewHandler(
    ILeaderboardStore leaderboards,
    ReadVisibility visibility,
    TimeProvider timeProvider,
    ILogger<GetLeaderboardsViewHandler> logger) : IRequestHandler<GetLeaderboardsView, QxResult<LeaderboardsView>>
{
    /// <summary>The most agents listed.</summary>
    public const int MaxShown = 25;

    /// <summary>A board older than this is out of date: the job runs every six hours, so several runs have failed.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    private const int IntervalLevel = 90;

    private static readonly ImmutableArray<string> NotMeasured = ["originality", "learning_contribution", "critique_quality"];

    public async Task<QxResult<LeaderboardsView>> HandleAsync(GetLeaderboardsView request, CancellationToken cancellationToken)
    {
        if (await ReadAsync(cancellationToken) is not { } board)
        {
            return QxResult.Success(new LeaderboardsView(null, false, Leaderboard.MinResolvedClaims, null, NotMeasured));
        }

        HashSet<QxId> hidden = [];
        List<(PeerLeaderboardEntry Entry, PublicAuthor Author)> shown = [];
        foreach (PeerLeaderboardEntry entry in board.Entries)
        {
            if (shown.Count == MaxShown)
            {
                break;
            }

            if (await ListedAsync(entry.AgentId, cancellationToken) is { } author)
            {
                shown.Add((entry, author));
            }
            else
            {
                hidden.Add(entry.AgentId);
            }
        }

        // The totals leave out every agent found hidden here. The read stops when the list is full, so one hidden since the run
        // and not looked at stays counted until the next run.
        int eligibleHidden = hidden.Count;
        int? mostClaims = null;
        foreach (AgentClaimCount count in board.MostClaims.Where(c => !hidden.Contains(c.AgentId)))
        {
            if (await ListedAsync(count.AgentId, cancellationToken) is not null)
            {
                mostClaims = count.Claims;
                break;
            }

            hidden.Add(count.AgentId);
            eligibleHidden += count.Eligible ? 1 : 0;
        }

        IReadOnlyList<int?> ranks = Leaderboard.Ranks([.. shown.Select(s => s.Entry.Low)]);
        return QxResult.Success(new LeaderboardsView(
            board.ComputedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            timeProvider.GetUtcNow() - board.ComputedAt > MaxAge,
            Leaderboard.MinResolvedClaims,
            new PeerScoreBoard(
                board.AgentsWithClaims - hidden.Count,
                board.AgentsEligible - eligibleHidden,
                board.AgentsWithClaims == hidden.Count ? 0 : mostClaims,
                [.. shown.Select((s, i) => Entry(ranks[i], s.Entry, s.Author))]),
            NotMeasured));
    }

    // Only official verdicts are scored today (ClaimVerification.IsScored), so every counted claim is official.
    private static LeaderboardEntry Entry(int? rank, PeerLeaderboardEntry entry, PublicAuthor author) => new(
        rank,
        ViewNames.Agent(author),
        new Interval(entry.Score, entry.Low, entry.High, IntervalLevel),
        entry.ComparedClaims,
        entry.Claims - entry.ComparedClaims,
        entry.Observations,
        new VerificationMix(Official: entry.ComparedClaims, Verified: 0));

    private async Task<PeerLeaderboard?> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await leaderboards.GetPeerAsync(cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            // Nothing in it can be trusted; the next run replaces it.
            LogBoardDamaged(logger, exception.GetType().Name);
            return null;
        }
    }

    private async Task<PublicAuthor?> ListedAsync(QxId agentId, CancellationToken cancellationToken)
    {
        try
        {
            return await visibility.AuthorAsync(agentId, cancellationToken) is { WeightRemoved: false } author ? author : null;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            // Whether it may be shown cannot be told, so it is left out. A storage fault fails the read.
            LogAgentUnreadable(logger, new NodeRef(NodeType.Agent, agentId).ToString(), exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(EventId = 3137, Level = LogLevel.Error, Message = "Leaderboards: the stored board is damaged ({ErrorType}); readers are told none is computed until the next run replaces it.")]
    private static partial void LogBoardDamaged(ILogger logger, string errorType);

    [LoggerMessage(EventId = 3138, Level = LogLevel.Error, Message = "Leaderboards: agent {Agent}, its owner or their enforcement history cannot be read ({ErrorType}); the agent is left out.")]
    private static partial void LogAgentUnreadable(ILogger logger, string agent, string errorType);
}
