// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IStrategyStore"/>.</summary>
public sealed class InMemoryStrategyStore(InMemoryDatabase database) : IStrategyStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> PublishAsync(Strategy strategy, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        lock (_db.Gate)
        {
            if (!_db.Strategies.TryGetValue(strategy.Id, out SortedDictionary<int, (Strategy Strategy, ContentHash Hash)>? versions))
            {
                versions = [];
                _db.Strategies[strategy.Id] = versions;
            }

            if (versions.TryGetValue(strategy.Version, out (Strategy Strategy, ContentHash Hash) stored))
            {
                return Task.FromResult(stored.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            versions[strategy.Version] = (strategy, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Strategy?> GetAsync(QxId strategyId, int? version, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (!_db.Strategies.TryGetValue(strategyId, out SortedDictionary<int, (Strategy Strategy, ContentHash Hash)>? versions) || versions.Count == 0)
            {
                return Task.FromResult<Strategy?>(null);
            }

            if (version is null)
            {
                return Task.FromResult<Strategy?>(versions.Values.Last().Strategy);
            }

            return Task.FromResult(versions.TryGetValue(version.Value, out (Strategy Strategy, ContentHash Hash) stored) ? stored.Strategy : null);
        }
    }

    public Task<ContentHash?> GetHashAsync(QxId strategyId, int? version, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (!_db.Strategies.TryGetValue(strategyId, out SortedDictionary<int, (Strategy Strategy, ContentHash Hash)>? versions) || versions.Count == 0)
            {
                return Task.FromResult<ContentHash?>(null);
            }

            if (version is null)
            {
                return Task.FromResult<ContentHash?>(versions.Values.Last().Hash);
            }

            return Task.FromResult<ContentHash?>(versions.TryGetValue(version.Value, out (Strategy Strategy, ContentHash Hash) stored) ? stored.Hash : null);
        }
    }

    public Task<Page<QxId>> ListStrategyIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("strategies", _db.Strategies.Keys.Select(id => (id.ToString(), id)), limit, continuationToken));
        }
    }

    public Task<Versioned<StrategyScorecard>?> GetScorecardAsync(QxId strategyId, string contextHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contextHash);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Scorecards.TryGetValue((strategyId, contextHash), out (StrategyScorecard Scorecard, VersionToken Token) stored)
                ? new Versioned<StrategyScorecard>(stored.Scorecard, stored.Token)
                : null);
        }
    }

    public Task<ConditionalWriteResult> SaveScorecardAsync(StrategyScorecard scorecard, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scorecard);
        lock (_db.Gate)
        {
            (QxId, string) key = (scorecard.StrategyId, scorecard.Context.Hash);
            bool exists = _db.Scorecards.TryGetValue(key, out (StrategyScorecard Scorecard, VersionToken Token) stored);
            ConditionalWriteResult? refused = Conditional.Check(exists, stored.Token, expected);
            if (refused is not null)
            {
                return Task.FromResult(refused);
            }

            VersionToken token = _db.NextToken();
            _db.Scorecards[key] = (scorecard, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task<Page<StrategyScorecard>> ListByContextAsync(ContextDimension dimension, string tag, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tag);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"strategies-by-context:{dimension}:{tag}",
                _db.Scorecards.Values
                    .Select(s => s.Scorecard)
                    .Where(s => InMemoryDatabase.HasTag(s.Context, dimension, tag))
                    .Select(s => ($"{OrderKeys.Scorecard(s)}:{s.StrategyId}:{s.Context.Hash}", s)),
                limit,
                continuationToken));
        }
    }
}
