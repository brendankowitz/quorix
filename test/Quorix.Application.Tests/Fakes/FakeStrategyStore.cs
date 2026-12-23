// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeStrategyStore : IStrategyStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<VersionRef, (Strategy Strategy, ContentHash Hash)> _versions = [];

    public Task<WriteOutcome> PublishAsync(Strategy strategy, ContentHash hash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_versions.TryGetValue(strategy.Ref, out (Strategy Strategy, ContentHash Hash) existing))
            {
                return Task.FromResult(existing.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _versions[strategy.Ref] = (strategy, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Strategy?> GetAsync(QxId strategyId, int? version, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IEnumerable<Strategy> versions = _versions.Values.Select(v => v.Strategy).Where(s => s.Id == strategyId);
            return Task.FromResult(version is { } v ? versions.FirstOrDefault(s => s.Version == v) : versions.MaxBy(s => s.Version));
        }
    }

    public Task<ContentHash?> GetHashAsync(QxId strategyId, int? version, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IEnumerable<(Strategy Strategy, ContentHash Hash)> versions = _versions.Values.Where(v => v.Strategy.Id == strategyId);
            (Strategy Strategy, ContentHash Hash)? stored = version is { } v
                ? versions.Where(item => item.Strategy.Version == v).Select(item => ((Strategy, ContentHash)?)item).FirstOrDefault()
                : versions.OrderBy(item => item.Strategy.Version).Select(item => ((Strategy, ContentHash)?)item).LastOrDefault();
            return Task.FromResult(stored?.Hash);
        }
    }

    public Task<Versioned<StrategyScorecard>?> GetScorecardAsync(QxId strategyId, string contextHash, CancellationToken cancellationToken) =>
        Task.FromResult<Versioned<StrategyScorecard>?>(null);

    public Task<ConditionalWriteResult> SaveScorecardAsync(StrategyScorecard scorecard, VersionToken? expected, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Page<StrategyScorecard>> ListByContextAsync(ContextDimension dimension, string tag, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<StrategyScorecard>([], null));
}
