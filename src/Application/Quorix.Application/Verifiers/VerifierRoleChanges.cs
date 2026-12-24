// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Verifiers;

/// <summary>
/// Changes trusted verifier roles and records every change in the enforcement ledger. The role row holds its latest
/// change, so it is the ledger entry's outbox: the entry is written after the row, written again before the next change
/// and by every <c>verify-claims</c> run, always under the same ID, so a crash in between loses none and repeats none.
/// </summary>
public sealed class VerifierRoleChanges(IVerifierStore verifiers, IEnforcementStore enforcement, EnforcementLister lister, RulesOptions rules, TimeProvider timeProvider)
{
    /// <summary>IDs tried for one entry before giving up; each is taken by chance once in 4,096 for every other role change of its millisecond.</summary>
    public const int MaxIdAttempts = 8;

    /// <summary>The sanction reason that bars an agent from the role for good (Amendment A1, section 5.4).</summary>
    public const string FalseAttestation = "false_attestation";

    /// <summary>True when a sanction for a false attestation, not overturned since, bars the agent from the role, whether it is still in force or not.</summary>
    public async Task<bool> IsBarredAsync(QxId agentId, CancellationToken cancellationToken)
    {
        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Agent, agentId), cancellationToken);
        HashSet<QxId> superseded = [.. history.Where(a => a.Supersedes is not null).Select(a => a.Supersedes!.Value)];
        return history.Any(a => a.ReasonCode == FalseAttestation && a.Appeal != AppealState.Overturned && !superseded.Contains(a.Id));
    }

    /// <summary>
    /// Stores a change of the role read as <paramref name="current"/> (null when the agent never had one) and its ledger
    /// entry. False when the role changed since it was read: read it again and decide again.
    /// </summary>
    /// <param name="current">The role as read.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="state">The new state.</param>
    /// <param name="reasonCode">Why, one of <see cref="VerifierReasonCodes"/>.</param>
    /// <param name="changedBy">The operator, or null for the platform.</param>
    /// <param name="order">The operator request's order; for the platform, the role's own.</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    public async Task<bool> TryChangeAsync(
        Versioned<VerifierRole>? current, QxId agentId, VerifierRoleState state, string reasonCode, string? changedBy, long order, CancellationToken cancellationToken)
    {
        if (current is not null)
        {
            await RecordAsync(current.Value, cancellationToken);
        }

        // Later than the change before, whatever the clocks say, so the ledger lists changes in their order.
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset at = current is { Value: var before } && now < before.ChangedAt.AddMilliseconds(1) ? before.ChangedAt.AddMilliseconds(1) : now;
        VerifierRole changed = new(
            agentId,
            state,
            reasonCode,
            at,
            changedBy,
            (current?.Value.Sequence ?? 0) + 1,
            order,
            state == VerifierRoleState.Active || current is null ? at : current.Value.CheckedFrom,
            current is { Value.IsHeld: true } held ? held.Value.GrantedAt : at,
            rules.CurrentVersion);
        if ((await verifiers.SaveRoleAsync(changed, current?.Version, cancellationToken)).Status != ConditionalWriteStatus.Updated)
        {
            return false;
        }

        await RecordAsync(changed, cancellationToken);
        return true;
    }

    /// <summary>
    /// Stores the order of a revocation of a role the agent never had: no change, so no ledger entry. False when the
    /// agent has a role row by now.
    /// </summary>
    public async Task<bool> TryRememberRevocationAsync(QxId agentId, string changedBy, long order, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        VerifierRole never = new(agentId, VerifierRoleState.Revoked, VerifierReasonCodes.Revoked, now, changedBy, 0, order, now, now, rules.CurrentVersion);
        return (await verifiers.SaveRoleAsync(never, null, cancellationToken)).Status == ConditionalWriteStatus.Updated;
    }

    /// <summary>
    /// Writes the ledger entry of the role's latest change, and its row in the ledger's listing, if they are not there yet. An ID another action holds is passed
    /// over for the change's next one. The ledger deletes nothing and a refused append stores nothing, so a repeat passes
    /// over the same IDs and ends at the entry already written, or at the first free ID when there is none.
    /// </summary>
    /// <exception cref="InvalidOperationException">Other actions hold all <see cref="MaxIdAttempts"/> IDs.</exception>
    public async Task RecordAsync(VerifierRole role, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(role);
        if (role.Sequence == 0)
        {
            return;
        }

        for (int attempt = 0; attempt < MaxIdAttempts; attempt++)
        {
            EnforcementAction entry = EntryOf(role, attempt);
            if (await enforcement.AppendAsync(entry, cancellationToken) != WriteOutcome.Conflict)
            {
                // Listed after it is recorded: only then is it known which ID the change has.
                await lister.ListForSanctionAsync(entry, authorId: null, cancellationToken);
                return;
            }
        }

        throw new InvalidOperationException($"The enforcement ledger holds other actions under every ID of change {role.Sequence} of agent {role.AgentId}'s verifier role.");
    }

    /// <summary>
    /// The change as a ledger entry: a notice that is in force at no time, so it sanctions nothing. It says that the
    /// operator decided, never who: that stays on the role row.
    /// </summary>
    /// <param name="role">The role with its latest change.</param>
    /// <param name="attempt">Which of the change's IDs to use, from 0.</param>
    public static EnforcementAction EntryOf(VerifierRole role, int attempt)
    {
        ArgumentNullException.ThrowIfNull(role);
        NodeRef agent = new(NodeType.Agent, role.AgentId);
        return new EnforcementAction(
            IdOf(role, attempt),
            agent,
            SanctionStep.Notice,
            role.ReasonCode,
            [agent],
            role.ChangedBy is null ? DecisionMaker.Automated : DecisionMaker.Operator,
            [],
            role.ChangedAt,
            role.ChangedAt,
            AppealState.None,
            null)
        {
            RulesVersion = role.RulesVersion,
        };
    }

    // Jobs lease no ID instance, and a repeat must give the same ID, so it is made from the change itself: its time, and 12
    // bits of a hash as the sequence. The instance no generator has keeps it apart from every other action's ID, so a
    // sanction or quarantine never finds its ID taken by a role change; two role changes of one millisecond can still meet.
    private static QxId IdOf(VerifierRole role, int attempt)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"verifier-role:{role.AgentId}:{role.Sequence}:{attempt}"));
        return QxId.Create(role.ChangedAt, QxId.DerivedInstance, BinaryPrimitives.ReadUInt16BigEndian(hash) & QxId.MaxSequence);
    }
}
