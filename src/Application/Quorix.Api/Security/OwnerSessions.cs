// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// Owner sessions: an opaque token <c>qxos.{owner ID}.{43 base64url characters}</c>, 256 random bits, carried
/// only in the <see cref="CookieName"/> cookie (<c>Secure; HttpOnly; SameSite=Strict; Path=/</c>, host-only, so
/// page script cannot read it and no other subdomain can set it). Only the SHA-256 of the token is stored. The
/// owner ID in the token picks the storage partition; the hash is what authenticates. A session is minted only
/// after a passkey ceremony verified and its value never comes from the client, so there is nothing to fix
/// beforehand. Nothing is cached: every request reads the session row and the row of the passkey that started
/// it, so signing out or removing that passkey ends the session on every replica at once, whether or not the
/// session rows were cleared. With no data key configured, sign-in is off and no session is accepted. Sessions
/// are not renewed.
/// </summary>
public sealed class OwnerSessions(IOwnerCredentialStore store, OwnerSite site, OwnerDataProtector protector, IOptions<OwnerOptions> options, TimeProvider timeProvider)
{
    public const string CookieName = "__Host-qx_owner";

    public const string Prefix = "qxos.";

    // "qxos." + 13 + "." + 43.
    private const int TokenLength = 62;

    /// <summary>
    /// Mints a session for an owner who just proved <paramref name="passkey"/>, stores its hash and sets the cookie.
    /// <paramref name="passkey"/> is the row the proof was checked against (or the row just registered), so the
    /// session names that registration and no later one of the same credential. <paramref name="generation"/> is
    /// the owner's session generation as read before that proof was checked, so a sign-out everywhere at any
    /// point since leaves this session unaccepted, however late it is stored.
    /// </summary>
    public async Task<OwnerSession> IssueAsync(OwnerPasskey passkey, Guid generation, HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(passkey);
        ArgumentNullException.ThrowIfNull(context);
        QxId ownerId = passkey.OwnerId;
        DateTimeOffset now = timeProvider.GetUtcNow();

        // Housekeeping: an owner signs in rarely, so expired rows are cleared here instead of by a job.
        foreach (OwnerSession old in await store.ListSessionsAsync(ownerId, cancellationToken))
        {
            if (old.ExpiresAt <= now)
            {
                await store.RemoveSessionAsync(ownerId, old.TokenHash, cancellationToken);
            }
        }

        string token = Prefix + ownerId + "." + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        OwnerSession session = new(ownerId, Hash(token), passkey.CredentialHash, now, now + options.Value.SessionLifetime, passkey.Registration, generation);
        await store.AddSessionAsync(session, cancellationToken);
        context.Response.Cookies.Append(CookieName, token, Cookie(session.ExpiresAt));
        return session;
    }

    /// <summary>
    /// The unexpired session of a request sent by the site's own pages, or null: the <c>Origin</c> must be one of
    /// the site's (<see cref="OwnerSite"/>), on reads too, and the cookie must name a stored session.
    /// </summary>
    public async Task<OwnerSession?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!site.IsConfigured || !protector.IsConfigured || !site.Sent(context.Request) || Read(context) is not var (ownerId, hash))
        {
            return null;
        }

        if (await store.GetSessionAsync(ownerId, hash, cancellationToken) is not { } session || session.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return null;
        }

        // The passkey row decides, not the clean-up after a removal: a session whose passkey is gone, or that a
        // sign-in stored after the removal's sweep, is dead on its first request. The same credential registered
        // again is another registration with another value, whenever that happened, so it revives no session
        // and accepts none that the removed registration proved.
        if (await store.GetPasskeyAsync(ownerId, session.CredentialHash, cancellationToken) is not { Value: { } passkey } || passkey.Registration != session.PasskeyRegistration)
        {
            return null;
        }

        // Signing out everywhere is decided the same way, by one value on the owner rather than by which session
        // rows its sweep found: a session a sign-in stored after the sweep carries the earlier value.
        return await store.GetSessionGenerationAsync(ownerId, cancellationToken) == session.Generation ? session : null;
    }

    /// <summary>Ends the request's own session, if its cookie names one, and clears the cookie.</summary>
    public async Task EndAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Read(context) is var (ownerId, hash))
        {
            await store.RemoveSessionAsync(ownerId, hash, cancellationToken);
        }

        context.Response.Cookies.Delete(CookieName, Cookie(expires: null));
    }

    /// <summary>Ends every session of the owner, or only those <paramref name="startedBy"/>'s passkey started.</summary>
    public async Task EndAllAsync(QxId ownerId, ContentHash? startedBy, CancellationToken cancellationToken)
    {
        if (startedBy is null)
        {
            // First, and in one write: from here no session of an earlier generation is accepted, whether the
            // sweep below finds its row or a sign-in already under way stores it afterwards.
            await store.AdvanceSessionGenerationAsync(ownerId, Guid.NewGuid(), cancellationToken);
        }

        foreach (OwnerSession session in await store.ListSessionsAsync(ownerId, cancellationToken))
        {
            if (startedBy is null || session.CredentialHash == startedBy)
            {
                await store.RemoveSessionAsync(ownerId, session.TokenHash, cancellationToken);
            }
        }
    }

    private static (QxId OwnerId, ContentHash Hash)? Read(HttpContext context) =>
        context.Request.Cookies.TryGetValue(CookieName, out string? token)
        && token.Length == TokenLength
        && token.StartsWith(Prefix, StringComparison.Ordinal)
        && token.Split('.') is [_, string owner, { Length: 43 }]
        && QxId.TryParse(owner, out QxId ownerId)
            ? (ownerId, Hash(token))
            : null;

    private static ContentHash Hash(string token) => ContentHash.Of(Encoding.ASCII.GetBytes(token));

    private static CookieOptions Cookie(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = expires,
        IsEssential = true,
    };
}
