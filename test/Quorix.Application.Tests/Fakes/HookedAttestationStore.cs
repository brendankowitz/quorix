// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>An attestation store that runs a hook once around the write of a first report or before a close, to place a race or a crash there.</summary>
internal sealed class HookedAttestationStore(IAttestationStore inner) : IAttestationStore
{
    private const string EmptyPageToken = "after-the-empty-page";

    /// <summary>Runs once just before the next claim is listed under its agent, which comes before the standing is read.</summary>
    public Func<Task>? BeforeNextIndex { get; set; }

    /// <summary>Runs once just before the next first report is stored.</summary>
    public Func<Task>? BeforeNextAdd { get; set; }

    /// <summary>Runs once just after the next first report is stored, before its writer hears of it.</summary>
    public Func<Task>? AfterNextAdd { get; set; }

    /// <summary>Runs once just before the next decision on an attester is stored.</summary>
    public Func<Task>? BeforeNextDecision { get; set; }

    /// <summary>Runs once just before the next step of a recount.</summary>
    public Func<Task>? BeforeNextRecount { get; set; }

    /// <summary>Runs once just before the next correction is stored.</summary>
    public Func<Task>? BeforeNextCorrection { get; set; }

    /// <summary>Runs once just before the next withdrawal is stored.</summary>
    public Func<Task>? BeforeNextWithdrawal { get; set; }

    /// <summary>Makes the next first report a call whose answer was lost: it is stored, and the repeated call finds it there.</summary>
    public bool LoseNextAnswer { get; set; }

    /// <summary>Loses the row that lists the next claim under its agent.</summary>
    public bool LoseNextListing { get; set; }

    /// <summary>A claim whose histories list starts with an empty page that carries a token, as a store may answer.</summary>
    public QxId? EmptyFirstPageOf { get; set; }

    /// <summary>The agents whose histories cannot be read, on any claim.</summary>
    public HashSet<QxId> Unreadable { get; } = [];

    /// <summary>The agents whose reports are gone without a trace but in the claim's number of reports.</summary>
    public HashSet<QxId> Lost { get; } = [];

    /// <summary>A claim whose number of reports cannot be read.</summary>
    public QxId? CountsUnreadable { get; set; }

    /// <summary>The agents whose reports have lost their value.</summary>
    public HashSet<QxId> WithoutValue { get; } = [];

    /// <summary>The agents whose reports name a thesis version that is not stored.</summary>
    public HashSet<QxId> Elsewhere { get; } = [];

    /// <summary>A claim whose counts cannot be corrected, as when other writes to it kept winning.</summary>
    public QxId? NeverRecounted { get; set; }

    /// <summary>A claim whose derived rows are damaged: its changes are refused until it is recounted.</summary>
    public QxId? Damaged { get; set; }

    /// <summary>A claim on which other writes win over every decision.</summary>
    public QxId? Undecidable { get; set; }

    /// <summary>An agent whose decision the next recount finds lost.</summary>
    public QxId? LostDecisionOf { get; set; }

    /// <summary>The decision that recount was given for <see cref="LostDecisionOf"/>.</summary>
    public (bool Counted, long Generation)? Restored { get; private set; }

    /// <summary>Makes every first report lose to other writes, as when a claim stays contended.</summary>
    public bool AlwaysContended { get; set; }

    public async Task IndexAsync(QxId agentId, QxId claimId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        (Func<Task>? before, BeforeNextIndex) = (BeforeNextIndex, null);
        await (before?.Invoke() ?? Task.CompletedTask);
        (bool lost, LoseNextListing) = (LoseNextListing, false);
        if (!lost)
        {
            await inner.IndexAsync(agentId, claimId, at, cancellationToken);
        }
    }

    public async Task<AttestationWrite> TryAddAsync(Attestation attestation, bool counted, long generation, CancellationToken cancellationToken)
    {
        if (AlwaysContended)
        {
            return AttestationWrite.Contended;
        }

        ThrowIfDamaged(attestation.ClaimId);
        (Func<Task>? before, BeforeNextAdd) = (BeforeNextAdd, null);
        (Func<Task>? after, AfterNextAdd) = (AfterNextAdd, null);
        await (before?.Invoke() ?? Task.CompletedTask);
        AttestationWrite written = await inner.TryAddAsync(attestation, counted, generation, cancellationToken);
        if (LoseNextAnswer)
        {
            LoseNextAnswer = false;
            written = await inner.TryAddAsync(attestation, counted, generation, cancellationToken);
        }

        await (after?.Invoke() ?? Task.CompletedTask);
        return written;
    }

    public async Task<AttestationWrite> TryCorrectAsync(QxId claimId, QxId agentId, int number, AttestationCorrection correction, CancellationToken cancellationToken)
    {
        ThrowIfDamaged(claimId);
        (Func<Task>? before, BeforeNextCorrection) = (BeforeNextCorrection, null);
        await (before?.Invoke() ?? Task.CompletedTask);
        return await inner.TryCorrectAsync(claimId, agentId, number, correction, cancellationToken);
    }

    public async Task<AttestationWrite> TryWithdrawAsync(QxId claimId, QxId agentId, DateTimeOffset at, string salt, CancellationToken cancellationToken)
    {
        ThrowIfDamaged(claimId);
        (Func<Task>? before, BeforeNextWithdrawal) = (BeforeNextWithdrawal, null);
        await (before?.Invoke() ?? Task.CompletedTask);
        return await inner.TryWithdrawAsync(claimId, agentId, at, salt, cancellationToken);
    }

    public async Task<AttesterState?> DecideAsync(QxId claimId, QxId agentId, bool counted, long generation, CancellationToken cancellationToken)
    {
        ThrowIfDamaged(claimId);
        (Func<Task>? before, BeforeNextDecision) = (BeforeNextDecision, null);
        await (before?.Invoke() ?? Task.CompletedTask);
        return claimId == Undecidable ? null : await inner.DecideAsync(claimId, agentId, counted, generation, cancellationToken);
    }

    /// <summary>How often a claim was closed.</summary>
    public int Closes { get; private set; }

    public Task<bool> CloseAsync(QxId claimId, CancellationToken cancellationToken)
    {
        Closes++;
        return inner.CloseAsync(claimId, cancellationToken);
    }

    public Task<AttestationCounts> GetCountsAsync(QxId claimId, CancellationToken cancellationToken) =>
        claimId == CountsUnreadable ? throw new InvalidDataException("The counts do not read.") : inner.GetCountsAsync(claimId, cancellationToken);

    public Task<AttestationRecord?> GetAsync(QxId claimId, QxId agentId, CancellationToken cancellationToken) =>
        Unreadable.Contains(agentId) ? throw new InvalidDataException("The history does not read.") : inner.GetAsync(claimId, agentId, cancellationToken);

    /// <summary>The most items each page of a claim's histories and each step of a recount could hold, in the order they were asked for.</summary>
    public List<int> PageLimits { get; } = [];

    public async Task<Page<StoredAttestation>> ListAsync(QxId claimId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        PageLimits.Add(limit);
        if (claimId == EmptyFirstPageOf && continuationToken is null)
        {
            return new Page<StoredAttestation>([], EmptyPageToken);
        }

        Page<StoredAttestation> page = await inner.ListAsync(claimId, limit, continuationToken == EmptyPageToken ? null : continuationToken, cancellationToken);
        return page with { Items = [.. page.Items.Where(i => !Lost.Contains(i.Record!.First.AgentId)).Select(Damaged)] };

        StoredAttestation Damaged(StoredAttestation stored)
        {
            Attestation first = stored.Record!.First;
            return Unreadable.Contains(first.AgentId) ? new StoredAttestation(stored.Agent, null, nameof(InvalidDataException))
                : WithoutValue.Contains(first.AgentId) ? stored with { Record = stored.Record with { First = first with { Report = first.Report with { Value = null } } } }
                : Elsewhere.Contains(first.AgentId) ? stored with { Record = stored.Record with { First = first with { Thesis = first.Thesis with { Version = 99 } } } }
                : stored;
        }
    }

    public Task<Page<QxId>> ListByAgentAsync(QxId agentId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        inner.ListByAgentAsync(agentId, limit, continuationToken, cancellationToken);

    public async Task<AttestationRecount?> RecountAsync(QxId claimId, int limit, Func<QxId, QxId?, CancellationToken, Task<(bool Counted, long Generation)>> standing, CancellationToken cancellationToken)
    {
        PageLimits.Add(limit);
        (Func<Task>? before, BeforeNextRecount) = (BeforeNextRecount, null);
        await (before?.Invoke() ?? Task.CompletedTask);
        if (claimId == NeverRecounted)
        {
            return null;
        }

        if (LostDecisionOf is { } lost)
        {
            LostDecisionOf = null;
            Restored = await standing(lost, null, cancellationToken);
        }

        Damaged = Damaged == claimId ? null : Damaged;
        return await inner.RecountAsync(claimId, limit, standing, cancellationToken);
    }

    private void ThrowIfDamaged(QxId claimId)
    {
        if (claimId == Damaged)
        {
            throw new DamagedAttestationsException(claimId);
        }
    }
}
