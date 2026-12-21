// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Features.ClaimAgent;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OperatorClaimAgent;

/// <summary>
/// Finds or creates the operator-managed owner for the label, then completes the claim through
/// <see cref="AgentClaimer"/> under <see cref="ClaimAuthority.PlatformOperator"/>, which records the operator and the
/// <see cref="ClaimMethod.Operator"/> method with the redemption.
/// </summary>
/// <remarks>
/// Idempotent: the label's key is bound to one owner ID insert-if-absent, so the same label always resolves to
/// the same owner, also for concurrent runs; an owner record left missing by a run that stopped after binding is
/// created by the next. A fresh candidate ID is minted on every call because the binding decides which ID wins;
/// a losing candidate is never stored. Claiming the same agent for the same owner again reports success.
/// </remarks>
public sealed class OperatorClaimAgentHandler(
    IOwnerStore owners,
    IOwnerCredentialStore credentials,
    IQxIdGenerator ids,
    AgentClaimer claimer,
    TimeProvider timeProvider) : IRequestHandler<OperatorClaimAgent, QxResult<OperatorAgentClaimed>>
{
    public async Task<QxResult<OperatorAgentClaimed>> HandleAsync(OperatorClaimAgent request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Validate() is { Count: > 0 } problems)
        {
            return QxResult.Failure<OperatorAgentClaimed>(QxError.Invalid(problems));
        }

        QxId ownerId = await owners.BindOperatorOwnerAsync(request.OwnerLabel, ids.NewId(), cancellationToken);

        // Display names are one key space with passkey owners. An owner that signs in claims its own agents with
        // the claim token; binding an agent to it on a label alone would hand the agent to whoever holds that name.
        // The mark is written before the passkey count is read, so a takeover that links a passkey after this
        // check sees the mark and stops (OwnerChangeGuard).
        bool takeover = await OwnerChangeGuard.TakeoverUnderWayAsync(credentials, ownerId, timeProvider.GetUtcNow(), cancellationToken);
        if (await credentials.CountPasskeysAsync(ownerId, cancellationToken) > 0)
        {
            return QxResult.Failure<OperatorAgentClaimed>(QxError.Forbidden(
                "The owner with that label signs in with a passkey and claims its own agents from the claim URL; the operator cannot claim for it."));
        }

        if (takeover)
        {
            return QxResult.Failure<OperatorAgentClaimed>(QxError.Conflict(
                "The owner with that label is linking a passkey right now. Run the claim again in a few minutes; it is refused if the owner then signs in with a passkey."));
        }

        bool created = false;
        if (await owners.GetAsync(ownerId, cancellationToken) is null)
        {
            // AlreadyExists or Conflict means a concurrent run created it first; either way the owner exists.
            created = await owners.CreateAsync(new Owner(ownerId, request.OwnerLabel.DisplayName, IdentityVerified: false, timeProvider.GetUtcNow()), cancellationToken) == WriteOutcome.Created;
        }

        QxResult<AgentClaimed> claim = await claimer.ClaimAsync(ownerId, request.AgentId, new ClaimAuthority.PlatformOperator(request.OperatorName), cancellationToken);
        return claim.IsSuccess
            ? QxResult.Success(new OperatorAgentClaimed(claim.Value, ownerId, created))
            : QxResult.Failure<OperatorAgentClaimed>(claim.Error!);
    }
}
