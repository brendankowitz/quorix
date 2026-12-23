// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Agents and their unique handles.</summary>
public interface IAgentStore
{
    /// <summary>The most stored handles, reservations included, one <see cref="ListClaimedHandlesAsync"/> reads: as many as one page of a table holds.</summary>
    public const int MaxHandleRows = 1_000;

    /// <summary>
    /// Reserves <paramref name="handle"/> for <paramref name="agentId"/>, provisionally until
    /// <paramref name="unclaimedUntil"/> (the claim URL's expiry plus a grace period, so no redemption can still land once it passes). Returns true when the handle is now (or
    /// was already) reserved for this agent. A provisional reservation whose holder was never claimed and
    /// whose time passed before <paramref name="now"/> is taken over (conditionally, so one caller wins);
    /// otherwise returns false. Storage contract: one row per handle naming the agent and its provisional
    /// expiry (null once confirmed); a new reservation is an insert, a takeover an If-Match replace of the
    /// expired row. The unclaimed-agents sweep also releases expired reservations (<see cref="ReleaseHandleAsync"/>).
    /// </summary>
    Task<bool> TryReserveHandleAsync(Handle handle, QxId agentId, DateTimeOffset unclaimedUntil, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Makes the agent's provisional reservation permanent when an owner claims it (an If-Match replace of
    /// the handle row clearing its expiry; idempotent once confirmed). Returns false when the handle is no
    /// longer reserved for this agent (it expired and was taken over).
    /// </summary>
    Task<bool> ConfirmHandleAsync(Handle handle, QxId agentId, CancellationToken cancellationToken);

    /// <summary>Inserts an agent if absent. The handle must already be reserved for it.</summary>
    Task<WriteOutcome> CreateAsync(Agent agent, CancellationToken cancellationToken);

    /// <summary>Reads an agent with its concurrency token, or null.</summary>
    Task<Versioned<Agent>?> GetAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>Resolves a handle to its agent, or null.</summary>
    Task<Versioned<Agent>?> GetByHandleAsync(Handle handle, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces an agent (tier, keys, owner claim) only if the stored token equals <paramref name="expected"/>.
    /// Every successful update also writes the agent's row in its owner's agent list (idempotent) and
    /// removes it from a previous owner's, so an update that changes nothing repairs a list row an
    /// earlier update failed to write after its profile write.
    /// </summary>
    Task<ConditionalWriteResult> UpdateAsync(Agent agent, VersionToken expected, CancellationToken cancellationToken);

    /// <summary>
    /// Provisional handle reservations (never confirmed by a claim) whose provisional expiry is before
    /// <paramref name="expiredBefore"/>, in no set order, paged. A page may be empty while a token is returned.
    /// Storage contract: a filtered scan of the handles table, so a page costs one service call whatever it holds.
    /// </summary>
    Task<Page<ProvisionalHandle>> ListProvisionalHandlesAsync(DateTimeOffset expiredBefore, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// One page of the agent holding each handle, claimed or not, in no set order, for rebuild jobs. An agent without
    /// its handle was never claimed, so every claimed agent is listed. A page may be empty while a token is returned.
    /// A damaged row comes back without its agent, so the listing still goes on past it.
    /// Storage contract: a scan of the handles table (one row per handle), so a page costs one service call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<HandleHolder>> ListHandleHoldersAsync(int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> claimed handles that start with <paramref name="prefix"/> and the agent holding
    /// each, in handle order, so a handle equal to the prefix comes first. A damaged row comes back without its agent.
    /// Reservations no owner has claimed are passed by, because anyone can make them: they use up none of
    /// <paramref name="limit"/>, but they do count among the first <see cref="MaxHandleRows"/> rows with the prefix,
    /// which are all that is read. Storage contract: handles are partitioned by their first two characters, so this is
    /// one range read.
    /// </summary>
    /// <param name="prefix">At least two characters, as stored: lower case, without <c>@</c>.</param>
    /// <param name="limit">The most handles returned.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException"><paramref name="prefix"/> is shorter than two characters.</exception>
    Task<IReadOnlyList<HandleHolder>> ListClaimedHandlesAsync(string prefix, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the reservation if it is still the one read (<see cref="ProvisionalHandle.Version"/>), freeing the
    /// handle for any registration. Returns false when it changed since (confirmed, taken over) or is gone.
    /// </summary>
    Task<bool> ReleaseHandleAsync(ProvisionalHandle reservation, CancellationToken cancellationToken);
}
