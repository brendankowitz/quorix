// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Strategies, their versions and their per-context scorecards.</summary>
public interface IStrategyStore
{
    /// <summary>
    /// Writes one strategy version and updates its head atomically (one partition). Idempotent by
    /// ID, version and <paramref name="hash"/>, as <see cref="IThesisStore.PublishAsync"/>.
    /// </summary>
    Task<WriteOutcome> PublishAsync(Strategy strategy, ContentHash hash, CancellationToken cancellationToken);

    /// <summary>Reads one version, or the latest when <paramref name="version"/> is null. Returns null when absent.</summary>
    Task<Strategy?> GetAsync(QxId strategyId, int? version, CancellationToken cancellationToken);

    /// <summary>
    /// The hash the version was accepted with, or the latest version's hash when <paramref name="version"/> is null.
    /// Null when that version or its hash is absent. Reads only the stored hash.
    /// </summary>
    Task<ContentHash?> GetHashAsync(QxId strategyId, int? version, CancellationToken cancellationToken);

    /// <summary>
    /// One page of every stored strategy, in no set order, for jobs that scan them all. A page may be empty while a
    /// token is returned. Storage contract: a filtered scan of the head rows, so a page costs one service call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<QxId>> ListStrategyIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>The scorecard in one context with its concurrency token, or null when none has been computed.</summary>
    Task<Versioned<StrategyScorecard>?> GetScorecardAsync(QxId strategyId, string contextHash, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a scorecard. With <paramref name="expected"/> null the write is an insert that fails with
    /// <see cref="ConditionalWriteStatus.PreconditionFailed"/> if one exists; otherwise it replaces the
    /// scorecard only if the stored token equals <paramref name="expected"/>.
    /// </summary>
    Task<ConditionalWriteResult> SaveScorecardAsync(StrategyScorecard scorecard, VersionToken? expected, CancellationToken cancellationToken);

    /// <summary>
    /// Scorecards of strategies whose context includes <paramref name="tag"/> in <paramref name="dimension"/>,
    /// best first (the ByContext projection).
    /// </summary>
    Task<Page<StrategyScorecard>> ListByContextAsync(ContextDimension dimension, string tag, int limit, string? continuationToken, CancellationToken cancellationToken);
}
