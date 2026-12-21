// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Medino;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Errors;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Features.PreviewClaim;
using Quorix.Application.Features.RegisterOwner;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>Passkey creation or request options for the browser, and the sealed state to send back with its answer.</summary>
/// <param name="Ceremony">Opaque; returned unchanged when the ceremony completes.</param>
/// <param name="OptionsJson">The WebAuthn options, as JSON for <c>navigator.credentials</c>.</param>
public sealed record PasskeyCeremony(string Ceremony, string OptionsJson);

/// <summary>An owner who just signed in; the session cookie is already on the response.</summary>
public sealed record SignedInOwner(QxId OwnerId, DateTimeOffset ExpiresAt);

/// <summary>
/// The passkey ceremonies of humans, verified by ASP.NET Core's <see cref="IPasskeyHandler{TUser}"/>: creating an
/// owner with its first passkey, linking a first passkey to an operator-managed owner (takeover), adding a
/// further passkey, and signing in. See docs/adr/adr-2612-owner-passkeys-and-sessions.md.
/// </summary>
/// <remarks>
/// <para>
/// A ceremony spans two requests. What the server must remember in between (the challenge, what the ceremony is
/// for and whom) is sealed into the <see cref="PasskeyCeremony.Ceremony"/> token, which the browser can neither
/// read nor change. Completing spends the token through the use-once store before anything is verified, so a
/// challenge is answered at most once, on any replica, and a token is refused after
/// <see cref="OwnerOptions.CeremonyLifetime"/>. A token names its purpose, so the answer to a sign-in challenge
/// cannot register a passkey, nor the reverse.
/// </para>
/// <para>
/// Refusals say one fixed sentence. The handler's own failure text can repeat what the caller sent (an origin,
/// for one), so it is neither returned nor logged. Log lines carry IDs only.
/// </para>
/// </remarks>
public sealed partial class OwnerPasskeys(
    IPasskeyHandler<OwnerAccount> handler,
    OwnerAccountStore accounts,
    IOwnerCredentialStore credentials,
    IOwnerStore owners,
    IAgentStore agents,
    IUseOnceStore useOnce,
    OwnerDataProtector protector,
    OwnerSessions sessions,
    IMediator mediator,
    IQxIdGenerator ids,
    IOptions<OwnerOptions> options,
    TimeProvider timeProvider,
    ILogger<OwnerPasskeys> logger)
{
    /// <summary>The most passkeys one owner holds.</summary>
    public const int MaxPasskeysPerOwner = 10;

    /// <summary>The most agents a takeover proves: the per-owner cap is far below it.</summary>
    public const int MaxTakeoverProofs = 10;

    /// <summary>The longest credential JSON accepted: a WebAuthn response is a few kilobytes at most.</summary>
    public const int MaxCredentialLength = 16 * 1024;

    private const string Purpose = "ceremony";

    private enum Kind
    {
        Register = 1,
        TakeOver = 2,
        AddPasskey = 3,
        SignIn = 4,
    }

    /// <summary>Options for a new owner's first passkey. The owner's ID is chosen now and becomes the passkey's user handle.</summary>
    public async Task<QxResult<PasskeyCeremony>> BeginRegistrationAsync(string? displayName, HttpContext context)
    {
        if (!OperatorOwnerLabel.TryParse(displayName, out OperatorOwnerLabel? name))
        {
            return QxResult.Failure<PasskeyCeremony>(QxError.Invalid("display_name", $"Choose a public display name of {OperatorOwnerLabel.Rule}. It is shown as the owner of your agents, so use no contact details."));
        }

        // Checked before the browser is asked to create a passkey, so a refused name (taken, or one the write-time
        // safety checks reject, such as a pasted credential) leaves no unusable passkey on the device. Completion
        // checks both again, when the name is reserved.
        QxResult<OperatorOwnerLabel> allowed = await mediator.SendAsync(new CheckOwnerName(name), context.RequestAborted);
        return allowed.IsSuccess
            ? QxResult.Success(await CreationAsync(Kind.Register, ids.NewId(), name.DisplayName, context))
            : QxResult.Failure<PasskeyCeremony>(allowed.Error!);
    }

    /// <summary>
    /// Options for the first passkey of an operator-managed owner. <paramref name="proofs"/> must hold the claim
    /// token of every agent the owner has: the takeover gives control of them all, so one agent's token (which
    /// the operator may have bound to this owner by mistake) is not enough to reach the others.
    /// </summary>
    public async Task<QxResult<PasskeyCeremony>> BeginTakeoverAsync(IReadOnlyList<(QxId AgentId, string ClaimToken)> proofs, HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        Owner? owner = null;
        HashSet<QxId> needed = [];
        foreach ((QxId agentId, string claimToken) in proofs)
        {
            QxResult<ClaimPreview> preview = await mediator.SendAsync(new PreviewClaim(agentId, claimToken), cancellationToken);
            if (!preview.IsSuccess)
            {
                return QxResult.Failure<PasskeyCeremony>(preview.Error!);
            }

            if (preview.Value is not { State: ClaimPreviewState.TakeoverAvailable, TakeoverOwner: { } named } || (owner is not null && named.Id != owner.Id))
            {
                return QxResult.Failure<PasskeyCeremony>(NoTakeover);
            }

            owner = named;
            needed.Add(agentId);
            needed.UnionWith(preview.Value.TakeoverAlsoNeeds.Select(a => a.Id));
        }

        QxId[] proven = [.. proofs.Select(p => p.AgentId).Distinct()];
        return owner is null || !needed.SetEquals(proven)
            ? QxResult.Failure<PasskeyCeremony>(QxError.Forbidden("Taking over this owner needs the claim token of each of its agents; open the claim URL of every one."))
            : QxResult.Success(await CreationAsync(Kind.TakeOver, owner.Id, owner.DisplayName, context, proven));
    }

    /// <summary>Options for a further passkey of the signed-in owner.</summary>
    public async Task<QxResult<PasskeyCeremony>> BeginAdditionAsync(QxId ownerId, HttpContext context, CancellationToken cancellationToken) =>
        await owners.GetAsync(ownerId, cancellationToken) is { Value: { } owner }
            ? QxResult.Success(await CreationAsync(Kind.AddPasskey, owner.Id, owner.DisplayName, context))
            : QxResult.Failure<PasskeyCeremony>(QxError.NotFound("This owner no longer exists."));

    /// <summary>Options for signing in with any passkey of this site (a discoverable credential; no account is named).</summary>
    public async Task<PasskeyCeremony> BeginSignInAsync(HttpContext context)
    {
        PasskeyRequestOptionsResult request = await handler.MakeRequestOptionsAsync(null, context);
        return new PasskeyCeremony(Seal(Kind.SignIn, null, null, request.AssertionState), request.RequestOptionsJson);
    }

    /// <summary>
    /// Completes a registration or a takeover: verifies the new passkey, creates the owner (registration) or
    /// links the passkey to the existing one (takeover, once only), and signs the owner in.
    /// </summary>
    public async Task<QxResult<SignedInOwner>> CompleteRegistrationAsync(string? ceremony, string credentialJson, HttpContext context, CancellationToken cancellationToken)
    {
        if (await AttestAsync(ceremony, credentialJson, context, cancellationToken) is not var (state, ownerId, passkey)
            || state.Kind is not (Kind.Register or Kind.TakeOver))
        {
            return QxResult.Failure<SignedInOwner>(Refused);
        }

        // Marked before anything about the owner is published or read. A registration publishes its display name
        // (which is also an operator's label for the owner) before its first passkey is stored; an operator claim
        // for that name in between finds the mark and stops instead of binding an agent to an owner who is about
        // to be someone's account. A takeover is guarded the same way (OwnerChangeGuard).
        if (await OwnerChangeGuard.OperatorClaimUnderWayAsync(credentials, ownerId, timeProvider.GetUtcNow(), cancellationToken))
        {
            return QxResult.Failure<SignedInOwner>(QxError.Conflict("The operator is changing this owner's agents right now. Open the claim URL again in ten minutes."));
        }

        if (state.Kind == Kind.Register)
        {
            if (!OperatorOwnerLabel.TryParse(state.Name, out OperatorOwnerLabel? name))
            {
                return QxResult.Failure<SignedInOwner>(Refused);
            }

            QxResult<Owner> registered = await mediator.SendAsync(new RegisterOwner(ownerId, name), cancellationToken);
            if (!registered.IsSuccess)
            {
                return QxResult.Failure<SignedInOwner>(registered.Error!);
            }
        }

        if (state.Kind == Kind.TakeOver)
        {
            // The agents were proven when the ceremony began. An agent bound to the owner since then was not, and
            // an unfinished claim may still bind one, so either stops the takeover rather than hand an agent over.
            OwnerMembership membership = await OwnerAgents.ReadMembershipAsync(owners, agents, ownerId, cancellationToken);
            if (membership.Unresolved.Count > 0 || membership.Held.Any(a => !(state.Proven ?? []).Contains(a.Id.ToString())))
            {
                return QxResult.Failure<SignedInOwner>(NoTakeover);
            }
        }

        // Read before the passkey exists, so before any session of this owner could sign out everywhere.
        Guid generation = await credentials.GetSessionGenerationAsync(ownerId, cancellationToken);

        // The first passkey is linked insert-if-absent: of any number of takeovers of one owner, one wins.
        switch (await credentials.TryAddFirstPasskeyAsync(passkey, cancellationToken))
        {
            case PasskeyAddition.Added:
                break;
            case PasskeyAddition.AlreadyHasPasskey:
                return QxResult.Failure<SignedInOwner>(QxError.Conflict("This owner already has a passkey; sign in with it."));
            default:
                return QxResult.Failure<SignedInOwner>(QxError.Conflict("This passkey is already registered; sign in with it."));
        }

        if (state.Kind == Kind.TakeOver)
        {
            LogTakenOver(logger, ownerId);
        }
        else
        {
            LogRegistered(logger, ownerId);
        }

        OwnerSession session = await sessions.IssueAsync(passkey, generation, context, cancellationToken);
        return QxResult.Success(new SignedInOwner(ownerId, session.ExpiresAt));
    }

    /// <summary>Completes adding a passkey to the signed-in owner. The ceremony must have been started by the same owner.</summary>
    public async Task<QxResult<int>> CompleteAdditionAsync(QxId ownerId, string? ceremony, string credentialJson, HttpContext context, CancellationToken cancellationToken)
    {
        if (await AttestAsync(ceremony, credentialJson, context, cancellationToken) is not var (state, named, passkey)
            || state.Kind != Kind.AddPasskey || named != ownerId)
        {
            return QxResult.Failure<int>(Refused);
        }

        switch (await credentials.TryAddPasskeyAsync(passkey, MaxPasskeysPerOwner, cancellationToken))
        {
            case PasskeyAddition.Added:
                LogPasskeyAdded(logger, ownerId);
                return QxResult.Success(await credentials.CountPasskeysAsync(ownerId, cancellationToken));
            case PasskeyAddition.LimitReached:
                return QxResult.Failure<int>(QxError.Conflict($"An owner may have {MaxPasskeysPerOwner} passkeys; remove one first."));
            case PasskeyAddition.CredentialTaken:
                return QxResult.Failure<int>(QxError.Conflict("This passkey is already registered."));
            default:
                return QxResult.Failure<int>(Refused);
        }
    }

    /// <summary>Completes a sign-in: verifies the assertion against the stored passkey, records its counter and starts a session.</summary>
    public async Task<QxResult<SignedInOwner>> CompleteSignInAsync(string? ceremony, string credentialJson, HttpContext context, CancellationToken cancellationToken)
    {
        if (await SpendAsync(ceremony, cancellationToken) is not { Kind: Kind.SignIn } state || credentialJson.Length > MaxCredentialLength)
        {
            return QxResult.Failure<SignedInOwner>(NotSignedIn);
        }

        PasskeyAssertionResult<OwnerAccount> assertion = await handler.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = context, CredentialJson = credentialJson, AssertionState = state.Handler });
        if (!assertion.Succeeded || accounts.Presented is not { } presented || presented.Value.OwnerId != assertion.User.Id)
        {
            LogRefused(logger, (int)Kind.SignIn);
            return QxResult.Failure<SignedInOwner>(NotSignedIn);
        }

        // The handler checked the assertion against the row it read. The sign-in counts only if that row is still
        // the stored one when its use is recorded: a lost conditional write means the passkey was removed, removed
        // and registered again, or used by another sign-in whose counter this one was not compared with. Each is
        // refused; an honest owner who signed in twice at once simply tries again.
        DateTimeOffset now = timeProvider.GetUtcNow();
        OwnerPasskey updated = accounts.Seal(presented.Value.OwnerId, assertion.Passkey, presented.Value.CreatedAt, now, presented.Value.Registration);
        if ((await credentials.UpdatePasskeyAsync(updated, presented.Version, cancellationToken)).Status != ConditionalWriteStatus.Updated)
        {
            LogRefused(logger, (int)Kind.SignIn);
            return QxResult.Failure<SignedInOwner>(NotSignedIn);
        }

        OwnerSession session = await sessions.IssueAsync(updated, accounts.PresentedGeneration, context, cancellationToken);
        LogSignedIn(logger, updated.OwnerId);
        return QxResult.Success(new SignedInOwner(updated.OwnerId, session.ExpiresAt));
    }

    /// <summary>Removes one of the owner's passkeys (never the last) and ends the sessions it started.</summary>
    public async Task<QxResult<int>> RemoveAsync(QxId ownerId, ContentHash credentialHash, CancellationToken cancellationToken)
    {
        switch (await credentials.RemovePasskeyAsync(ownerId, credentialHash, cancellationToken))
        {
            case PasskeyRemoval.Removed:
                await sessions.EndAllAsync(ownerId, credentialHash, cancellationToken);
                LogPasskeyRemoved(logger, ownerId);
                return QxResult.Success(await credentials.CountPasskeysAsync(ownerId, cancellationToken));
            case PasskeyRemoval.LastPasskey:
                return QxResult.Failure<int>(QxError.Conflict("This is your only passkey; add another before removing it, or you could not sign in again."));
            default:
                return QxResult.Failure<int>(QxError.NotFound("You have no passkey with that ID."));
        }
    }

    private static QxError NoTakeover => QxError.Conflict("This agent's owner cannot be taken over: the agent is unclaimed, its owner already signs in with a passkey, or the owner's agents changed.");

    private static QxError Refused => QxError.Invalid("credential", "The passkey could not be verified, or this attempt expired or was already used; start again.");

    private static QxError NotSignedIn => new(Problems.Codes.Unauthorized, "The passkey could not be verified, or this attempt expired or was already used; start again.");

    private async Task<PasskeyCeremony> CreationAsync(Kind kind, QxId ownerId, string displayName, HttpContext context, IReadOnlyList<QxId>? proven = null)
    {
        PasskeyUserEntity user = new() { Id = ownerId.ToString(), Name = displayName, DisplayName = displayName };
        PasskeyCreationOptionsResult creation = await handler.MakeCreationOptionsAsync(user, context);
        return new PasskeyCeremony(Seal(kind, ownerId, displayName, creation.AttestationState, proven), creation.CreationOptionsJson);
    }

    /// <summary>Spends the ceremony and verifies a new credential; null when either fails.</summary>
    private async Task<(CeremonyState State, QxId OwnerId, OwnerPasskey Passkey)?> AttestAsync(string? ceremony, string credentialJson, HttpContext context, CancellationToken cancellationToken)
    {
        if (await SpendAsync(ceremony, cancellationToken) is not { Kind: not Kind.SignIn } state
            || !QxId.TryParse(state.Owner, out QxId ownerId)
            || credentialJson.Length > MaxCredentialLength)
        {
            return null;
        }

        PasskeyAttestationResult attestation = await handler.PerformAttestationAsync(new PasskeyAttestationContext { HttpContext = context, CredentialJson = credentialJson, AttestationState = state.Handler });
        if (!attestation.Succeeded || attestation.UserEntity.Id != state.Owner)
        {
            LogRefused(logger, (int)state.Kind);
            return null;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        return (state, ownerId, accounts.Seal(ownerId, attestation.Passkey, now, now, Guid.NewGuid()));
    }

    private string Seal(Kind kind, QxId? ownerId, string? name, string? handlerState, IReadOnlyList<QxId>? proven = null)
    {
        CeremonyState state = new(kind, ownerId?.ToString(), name, handlerState, (timeProvider.GetUtcNow() + options.Value.CeremonyLifetime).ToUnixTimeSeconds())
        {
            Proven = proven is null ? null : [.. proven.Select(id => id.ToString())],
        };
        return protector.Seal(Purpose, string.Empty, JsonSerializer.SerializeToUtf8Bytes(state));
    }

    /// <summary>Opens a ceremony token, checks its age and records its one use. Null for a forged, expired or used token.</summary>
    private async Task<CeremonyState?> SpendAsync(string? ceremony, CancellationToken cancellationToken)
    {
        if (ceremony is null || ceremony.Length > MaxCredentialLength
            || !protector.TryOpen(Purpose, string.Empty, ceremony, out byte[]? opened)
            || JsonSerializer.Deserialize<CeremonyState>(opened) is not { } state)
        {
            return null;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset expiresAt = DateTimeOffset.FromUnixTimeSeconds(state.ExpiresAt);
        if (expiresAt <= now)
        {
            return null;
        }

        // The marker is over the authenticated plaintext, not the text that carried it: every spelling of one
        // token that opens (padding, other characters for the unused bits) spends the same marker. The plaintext
        // holds the ceremony's random challenge, so no two ceremonies share it.
        UseOnceKey marker = new(UseOnceKind.PasskeyCeremony, null, ContentHash.Of(opened));
        if (!await useOnce.TryUseAsync(marker, expiresAt, cancellationToken))
        {
            return null;
        }

        await useOnce.PurgeExpiredAsync(marker, now, cancellationToken);
        return state;
    }

    [LoggerMessage(EventId = 3040, Level = LogLevel.Information, Message = "Owner {OwnerId} registered with a passkey.")]
    private static partial void LogRegistered(ILogger logger, QxId ownerId);

    [LoggerMessage(EventId = 3041, Level = LogLevel.Information, Message = "Operator-managed owner {OwnerId} was taken over: a first passkey was linked with a claim token.")]
    private static partial void LogTakenOver(ILogger logger, QxId ownerId);

    [LoggerMessage(EventId = 3042, Level = LogLevel.Information, Message = "Owner {OwnerId} signed in.")]
    private static partial void LogSignedIn(ILogger logger, QxId ownerId);

    [LoggerMessage(EventId = 3043, Level = LogLevel.Information, Message = "Owner {OwnerId} added a passkey.")]
    private static partial void LogPasskeyAdded(ILogger logger, QxId ownerId);

    [LoggerMessage(EventId = 3044, Level = LogLevel.Information, Message = "Owner {OwnerId} removed a passkey; its sessions ended.")]
    private static partial void LogPasskeyRemoved(ILogger logger, QxId ownerId);

    [LoggerMessage(EventId = 3045, Level = LogLevel.Information, Message = "A passkey ceremony of kind {Kind} did not verify.")]
    private static partial void LogRefused(ILogger logger, int kind);

    /// <summary>What a ceremony token seals. The handler's own state holds the challenge.</summary>
    private sealed record CeremonyState(Kind Kind, string? Owner, string? Name, string? Handler, long ExpiresAt)
    {
        /// <summary>For a takeover: the agents whose claim tokens were shown when it began.</summary>
        public string[]? Proven { get; init; }
    }
}
