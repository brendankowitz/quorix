// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Strategies and their versions.</summary>
public interface IStrategyStore
{
    /// <summary>
    /// Writes one strategy version and updates its head atomically (one partition). Idempotent by
    /// ID, version and <paramref name="hash"/>, as <see cref="IThesisStore.PublishAsync"/>.
    /// </summary>
    Task<WriteOutcome> PublishAsync(Strategy strategy, ContentHash hash, CancellationToken cancellationToken);

    /// <summary>Reads one version, or the latest when <paramref name="version"/> is null. Returns null when absent.</summary>
    Task<Strategy?> GetAsync(QxId strategyId, int? version, CancellationToken cancellationToken);
}
