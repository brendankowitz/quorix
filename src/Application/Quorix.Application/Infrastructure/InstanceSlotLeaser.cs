// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Infrastructure;

/// <summary>
/// Claims an ID generator instance number for this process with a storage lease, and keeps it. Every
/// process that mints IDs in the same <see cref="Pool"/> (API replicas and workers) runs one, so no two
/// running processes share an instance and so no two can mint the same <see cref="QxId"/>.
/// <list type="bullet">
/// <item>Leases last <see cref="LeaseDuration"/> and are renewed every <see cref="RenewEvery"/>; a renewal
/// never moves the expiry earlier, and a release never below the highest timestamp granted plus the margin,
/// so a clock that steps back cannot hand a successor milliseconds this process already used.</item>
/// <item>The instance is offered only until <see cref="SafetyMargin"/> before the lease's expiry, so a
/// process whose renewals fail stops minting before another can claim the slot, even with clock skew
/// between them up to the margin; and because IDs carry their millisecond, the two never overlap.</item>
/// <item>A renewal refused because the row changed means the slot was lost: minting stops at once and the
/// next tick claims a free slot. With all 15 slots held, the process holds none and stays unready.</item>
/// <item>Each acquisition records the time it was claimed, kept across renewals, and timestamps before it
/// are refused: a minter that picked its millisecond under an earlier slot and stalled while the slot
/// changed must not stamp that millisecond with the new slot, which its previous holder may have used.</item>
/// </list>
/// Host it with <see cref="RunAsync"/> (a hosted service) and report readiness from <see cref="IsHolding"/>.
/// </summary>
public sealed partial class InstanceSlotLeaser(IInstanceSlotStore store, TimeProvider timeProvider, ILogger<InstanceSlotLeaser> logger) : IInstanceIdSource
{
    /// <summary>The pool every Quorix process that writes to one storage account shares.</summary>
    public const string Pool = "qxid";

    public static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan RenewEvery = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan SafetyMargin = TimeSpan.FromSeconds(20);

    private readonly string _holder = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private readonly Lock _gate = new();
    private Versioned<InstanceSlotLease>? _held;
    private DateTimeOffset _validFrom;
    private DateTimeOffset _highestGranted;

    /// <summary>True while this process may mint IDs.</summary>
    public bool IsHolding => TryGetInstance(out _);

    /// <summary>The instance this process may stamp on IDs minted now. A check only: it grants nothing.</summary>
    public bool TryGetInstance(out int instance) => Check(timeProvider.GetUtcNow(), grant: false, out instance);

    /// <summary>
    /// The instance for IDs stamped at <paramref name="at"/>: held, <paramref name="at"/> no earlier than
    /// the acquisition that is held now, and at least <see cref="SafetyMargin"/> before the lease's expiry.
    /// The generator asks right before stamping, so <paramref name="at"/> is recorded as granted:
    /// <see cref="ReleaseAsync"/> never shortens the lease below the highest granted timestamp.
    /// </summary>
    public bool TryGetInstance(DateTimeOffset at, out int instance) => Check(at, grant: true, out instance);

    private bool Check(DateTimeOffset at, bool grant, out int instance)
    {
        lock (_gate)
        {
            if (_held is { } held && at >= _validFrom && at < held.Value.ExpiresAt - SafetyMargin)
            {
                if (grant && at > _highestGranted)
                {
                    _highestGranted = at;
                }

                instance = held.Value.Slot;
                return true;
            }
        }

        instance = -1;
        return false;
    }

    /// <summary>Renews the held lease, or claims a free slot when none is held. Storage failures are logged, not thrown.</summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        Versioned<InstanceSlotLease>? held;
        lock (_gate)
        {
            held = _held;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        try
        {
            if (held is not null && now < held.Value.ExpiresAt)
            {
                // Never earlier than the lease being renewed: every timestamp granted under it is at least
                // SafetyMargin before its expiry, and a clock that stepped back must not pull that in.
                DateTimeOffset expiresAt = Max(now + LeaseDuration, held.Value.ExpiresAt);
                Versioned<InstanceSlotLease>? renewed = await store.TryRenewAsync(held.Value with { ExpiresAt = expiresAt }, held.Version, cancellationToken);
                if (renewed is not null)
                {
                    Renew(held, renewed);
                    return;
                }

                LogLost(logger, held.Value.Slot);
            }

            Drop();
            const int Slots = QxId.MaxGeneratorInstance + 1;
            int start = RandomNumberGenerator.GetInt32(Slots);
            for (int i = 0; i < Slots; i++)
            {
                int slot = (start + i) % Slots;
                if (await store.TryClaimAsync(new InstanceSlotLease(Pool, slot, _holder, now + LeaseDuration), now, cancellationToken) is { } claimed)
                {
                    // IDs carry whole milliseconds, so the claim's millisecond is floored: the slot's previous
                    // holder stopped minting at least SafetyMargin before its lease expired, long before now.
                    Acquire(claimed, DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds()));
                    LogClaimed(logger, slot);
                    return;
                }
            }

            LogAllHeld(logger);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The lease, if any, lapses by time on its own (TryGetInstance checks the margin).
            LogFailed(logger, exception);
        }
    }

    /// <summary>Ticks every <see cref="RenewEvery"/> until cancelled, then releases the slot.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await TickAsync(cancellationToken);
                await Task.Delay(RenewEvery, timeProvider, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down.
        }

        await ReleaseAsync();
    }

    /// <summary>
    /// Stops minting and shortens the held lease to <see cref="SafetyMargin"/> after the later of now and the
    /// highest timestamp granted under it (never past its current expiry), so another process can take the
    /// slot soon but not at once: a successor whose clock runs behind ours, or a clock of ours that stepped
    /// back after minting, could otherwise let it mint IDs in milliseconds this process already used. The row
    /// is never deleted.
    /// </summary>
    public async Task ReleaseAsync()
    {
        Versioned<InstanceSlotLease>? held;
        DateTimeOffset highestGranted;
        lock (_gate)
        {
            (held, _held, highestGranted) = (_held, null, _highestGranted);
        }

        if (held is not null)
        {
            DateTimeOffset expiresAt = Min(Max(timeProvider.GetUtcNow(), highestGranted) + SafetyMargin, held.Value.ExpiresAt);
            try
            {
                await store.TryRenewAsync(held.Value with { ExpiresAt = expiresAt }, held.Version, CancellationToken.None);
            }
            catch (Exception exception)
            {
                LogReleaseFailed(logger, exception, held.Value.Slot);
            }
        }
    }

    private void Acquire(Versioned<InstanceSlotLease> claimed, DateTimeOffset validFrom)
    {
        lock (_gate)
        {
            (_held, _validFrom, _highestGranted) = (claimed, validFrom, DateTimeOffset.MinValue);
        }
    }

    /// <summary>Keeps the acquisition's valid-from; only the lease that was renewed is replaced.</summary>
    private void Renew(Versioned<InstanceSlotLease> previous, Versioned<InstanceSlotLease> renewed)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_held, previous))
            {
                _held = renewed;
            }
        }
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private void Drop()
    {
        lock (_gate)
        {
            _held = null;
        }
    }

    [LoggerMessage(EventId = 3010, Level = LogLevel.Information, Message = "Claimed ID instance {Slot}.")]
    private static partial void LogClaimed(ILogger logger, int slot);

    [LoggerMessage(EventId = 3011, Level = LogLevel.Error, Message = "ID instance {Slot} was lost to another process; no IDs are minted until a slot is claimed again.")]
    private static partial void LogLost(ILogger logger, int slot);

    [LoggerMessage(EventId = 3012, Level = LogLevel.Error, Message = "Every ID instance is held by another process; this process stays unready.")]
    private static partial void LogAllHeld(ILogger logger);

    [LoggerMessage(EventId = 3013, Level = LogLevel.Error, Message = "Renewing or claiming the ID instance failed; retrying.")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3014, Level = LogLevel.Warning, Message = "Releasing ID instance {Slot} failed; it lapses when its lease expires.")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception, int slot);
}
