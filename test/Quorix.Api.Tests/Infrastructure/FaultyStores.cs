// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>A strategy store that counts the strategies it created and can fail the next publishes, over a real InMemory store.</summary>
public sealed class FaultyStrategyStore(IStrategyStore inner) : IStrategyStore
{
    private int _created;
    private int _failures;

    /// <summary>Strategies stored for the first time.</summary>
    public int Created => Volatile.Read(ref _created);

    /// <summary>Makes the next <paramref name="count"/> publishes throw before writing.</summary>
    public void FailNext(int count) => Volatile.Write(ref _failures, count);

    public async Task<WriteOutcome> PublishAsync(Strategy strategy, ContentHash hash, CancellationToken cancellationToken)
    {
        if (Interlocked.Decrement(ref _failures) >= 0)
        {
            throw new IOException("storage unavailable");
        }

        WriteOutcome outcome = await inner.PublishAsync(strategy, hash, cancellationToken);
        if (outcome == WriteOutcome.Created)
        {
            Interlocked.Increment(ref _created);
        }

        return outcome;
    }

    /// <summary>When set, strategy reads never answer until cancelled; <see cref="ReadEntered"/> completes when one starts.</summary>
    public bool HangReads { get; set; }

    public TaskCompletionSource ReadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<Strategy?> GetAsync(QxId strategyId, int? version, CancellationToken cancellationToken)
    {
        if (HangReads)
        {
            ReadEntered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return await inner.GetAsync(strategyId, version, cancellationToken);
    }

    public Task<ContentHash?> GetHashAsync(QxId strategyId, int? version, CancellationToken cancellationToken) =>
        inner.GetHashAsync(strategyId, version, cancellationToken);

    public Task<Page<QxId>> ListStrategyIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken) =>
        inner.ListStrategyIdsAsync(limit, continuationToken, cancellationToken);

    public Task<Versioned<StrategyScorecard>?> GetScorecardAsync(QxId strategyId, string contextHash, CancellationToken cancellationToken) => inner.GetScorecardAsync(strategyId, contextHash, cancellationToken);

    public Task<ConditionalWriteResult> SaveScorecardAsync(StrategyScorecard scorecard, VersionToken? expected, CancellationToken cancellationToken) => inner.SaveScorecardAsync(scorecard, expected, cancellationToken);

    public Task<Page<StrategyScorecard>> ListByContextAsync(ContextDimension dimension, string tag, int limit, string? continuationToken, CancellationToken cancellationToken) => inner.ListByContextAsync(dimension, tag, limit, continuationToken, cancellationToken);
}

/// <summary>A transparency log that can fail its next single appends, over a real InMemory log.</summary>
public sealed class FaultyTransparencyLog(ITransparencyLog inner) : ITransparencyLog
{
    private int _failures;

    /// <summary>Makes the next <paramref name="count"/> single appends throw.</summary>
    public void FailNext(int count) => Volatile.Write(ref _failures, count);

    public Task<TransparencyLogEntry> AppendAsync(NodeRef node, int? version, ContentHash hash, DateTimeOffset appendedAt, CancellationToken cancellationToken) =>
        Interlocked.Decrement(ref _failures) >= 0
            ? throw new IOException("log unavailable")
            : inner.AppendAsync(node, version, hash, appendedAt, cancellationToken);

    public Task<IReadOnlyList<TransparencyLogEntry>> AppendAsync(IReadOnlyList<TransparencyLogLeaf> leaves, DateTimeOffset appendedAt, CancellationToken cancellationToken) =>
        inner.AppendAsync(leaves, appendedAt, cancellationToken);

    public Task<IReadOnlyList<TransparencyLogEntry>> FindAsync(NodeRef node, int? version, CancellationToken cancellationToken) =>
        inner.FindAsync(node, version, cancellationToken);
}

/// <summary>An idempotency store that drops lease releases, as a process that crashed before releasing would.</summary>
public sealed class CrashingIdempotencyStore(IIdempotencyStore inner) : IIdempotencyStore
{
    public Task<IdempotencyStart> TryStartAsync(IdempotencyRecord pending, DateTimeOffset now, CancellationToken cancellationToken) => inner.TryStartAsync(pending, now, cancellationToken);

    public Task<ConditionalWriteResult> CompleteAsync(IdempotencyRecord completed, VersionToken expected, CancellationToken cancellationToken) =>
        completed.Response is null && completed.ExpiresAt - completed.StartedAt < TimeSpan.FromMinutes(1)
            ? Task.FromResult(ConditionalWriteResult.PreconditionFailed)
            : inner.CompleteAsync(completed, expected, cancellationToken);

    public Task AbandonAsync(QxId agentId, ContentHash key, VersionToken expected, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken) => inner.PurgeExpiredAsync(agentId, now, cancellationToken);
}

/// <summary>An instrument store whose next insert can fail before it is stored or just after, over a real InMemory store.</summary>
public sealed class FaultyInstrumentStore(IInstrumentStore inner) : IInstrumentStore
{
    public bool FailBeforeAdd { get; set; }

    public bool FailAfterAdd { get; set; }

    /// <summary>The next read misses a listing, as one just before a rival's insert does.</summary>
    public bool HideNextRead { get; set; }

    public async Task<ProposedInstrument> AddAsync(ProposedInstrument instrument, CancellationToken cancellationToken)
    {
        if (FailBeforeAdd)
        {
            FailBeforeAdd = false;
            throw new IOException("storage unavailable");
        }

        ProposedInstrument stored = await inner.AddAsync(instrument, cancellationToken);
        if (FailAfterAdd)
        {
            FailAfterAdd = false;
            throw new IOException("the answer was lost");
        }

        return stored;
    }

    public Task<ProposedInstrument?> GetAsync(InstrumentRef instrument, CancellationToken cancellationToken)
    {
        bool hide = HideNextRead;
        HideNextRead = false;
        return hide ? Task.FromResult<ProposedInstrument?>(null) : inner.GetAsync(instrument, cancellationToken);
    }

    public Task<ProposedInstrument?> GetByIdAsync(QxId id, CancellationToken cancellationToken) => inner.GetByIdAsync(id, cancellationToken);

    public Task<ProposedInstrument?> GetByProposalAsync(QxId id, CancellationToken cancellationToken) => inner.GetByProposalAsync(id, cancellationToken);

    public Task<IReadOnlyList<ProposedInstrument>> ListAsync(string market, string? afterSymbol, int limit, CancellationToken cancellationToken) => inner.ListAsync(market, afterSymbol, limit, cancellationToken);

    public Task<IReadOnlyList<ProposedInstrument>> ListAllAsync(CancellationToken cancellationToken) => inner.ListAllAsync(cancellationToken);
}

/// <summary>An accepted queue that records what was enqueued and can fail its next enqueue.</summary>
public sealed class FaultyAcceptedWrites(IAcceptedQueue inner) : IAcceptedQueue
{
    public bool FailNext { get; set; }

    public List<AcceptedWrite> Enqueued { get; } = [];

    public async Task EnqueueAsync(AcceptedWrite message, TimeSpan? delay, CancellationToken cancellationToken)
    {
        if (FailNext)
        {
            FailNext = false;
            throw new IOException("queue unavailable");
        }

        await inner.EnqueueAsync(message, delay, cancellationToken);
        Enqueued.Add(message);
    }

    public Task<IReadOnlyList<QueueMessage<AcceptedWrite>>> ReceiveAsync(int maxMessages, TimeSpan visibilityTimeout, CancellationToken cancellationToken) => inner.ReceiveAsync(maxMessages, visibilityTimeout, cancellationToken);

    public Task CompleteAsync(QueueMessage<AcceptedWrite> message, CancellationToken cancellationToken) => inner.CompleteAsync(message, cancellationToken);
}

/// <summary>An idempotency store whose next recorded response never lands, as when the process dies after the write it answers for.</summary>
public sealed class LostResponseIdempotencyStore(IIdempotencyStore inner) : IIdempotencyStore
{
    public bool LoseNext { get; set; }

    public Task<IdempotencyStart> TryStartAsync(IdempotencyRecord pending, DateTimeOffset now, CancellationToken cancellationToken) => inner.TryStartAsync(pending, now, cancellationToken);

    public Task<ConditionalWriteResult> CompleteAsync(IdempotencyRecord completed, VersionToken expected, CancellationToken cancellationToken)
    {
        if (LoseNext && completed.Response is not null)
        {
            LoseNext = false;
            throw new IOException("storage unavailable");
        }

        return inner.CompleteAsync(completed, expected, cancellationToken);
    }

    public Task AbandonAsync(QxId agentId, ContentHash key, VersionToken expected, CancellationToken cancellationToken) => inner.AbandonAsync(agentId, key, expected, cancellationToken);

    public Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken) => inner.PurgeExpiredAsync(agentId, now, cancellationToken);
}

/// <summary>A quota store that can stop a request just before or just after its next charge, over a real InMemory store.</summary>
public sealed class FaultyQuotaStore(IQuotaStore inner) : IQuotaStore
{
    public bool FailBeforeCharge { get; set; }

    public bool FailAfterCharge { get; set; }

    /// <summary>When set, the next charge waits for this before it is taken; <see cref="Charging"/> completes meanwhile.</summary>
    public TaskCompletionSource? HoldBeforeCharge { get; set; }

    public TaskCompletionSource Charging { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When set, the next charge is taken and its answer then waits for this; <see cref="Charged"/> completes meanwhile.</summary>
    public TaskCompletionSource? HoldAfterCharge { get; set; }

    public TaskCompletionSource Charged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When set, a purge fails with this, or, for a cancellation, never ends by itself.</summary>
    public Exception? PurgeFault { get; set; }

    public TaskCompletionSource Purging { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The last purge asked for.</summary>
    public (QxId Agent, QxId? Owner, DateTimeOffset EndedBefore)? Purged { get; private set; }

    public async Task<QuotaDecision> TryConsumeAsync(QxId agentId, QxId ownerId, QuotaKind kind, DateTimeOffset windowStart, DateTimeOffset windowEnd, int agentLimit, int? ownerLimit, Guid? chargeId, CancellationToken cancellationToken)
    {
        if (FailBeforeCharge)
        {
            FailBeforeCharge = false;
            throw new IOException("storage unavailable");
        }

        if (HoldBeforeCharge is { } wait)
        {
            HoldBeforeCharge = null;
            Charging.TrySetResult();
            await wait.Task.WaitAsync(cancellationToken);
        }

        QuotaDecision decision = await inner.TryConsumeAsync(agentId, ownerId, kind, windowStart, windowEnd, agentLimit, ownerLimit, chargeId, cancellationToken);
        if (FailAfterCharge)
        {
            FailAfterCharge = false;
            throw new IOException("the answer was lost");
        }

        if (HoldAfterCharge is { } hold)
        {
            HoldAfterCharge = null;
            Charged.TrySetResult();
            await hold.Task.WaitAsync(cancellationToken);
        }

        return decision;
    }

    public async Task PurgeChargesAsync(QxId agentId, QxId? ownerId, DateTimeOffset endedBefore, CancellationToken cancellationToken)
    {
        Purged = (agentId, ownerId, endedBefore);
        Purging.TrySetResult();
        if (PurgeFault is OperationCanceledException)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (PurgeFault is { } fault)
        {
            throw fault;
        }

        await inner.PurgeChargesAsync(agentId, ownerId, endedBefore, cancellationToken);
    }

    public Task<int> GetUsedAsync(QuotaSubject subject, QxId id, QuotaKind kind, DateTimeOffset windowStart, CancellationToken cancellationToken) => inner.GetUsedAsync(subject, id, kind, windowStart, cancellationToken);
}
